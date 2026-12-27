#include "Connection.h"
#include <QCoreApplication>
#include <QJsonArray>
#include <iostream>

using namespace CuaMux::Panel;
using namespace std::chrono_literals;

namespace {
void check(bool ok, const char* why)
{
    if (!ok) throw std::runtime_error(why);
}

// A blocking byte stream. State and reply readers see independently delivered fragments.
struct Pair final : Link {
    std::mutex mutex;
    std::condition_variable event;
    QByteArray control, data;
    std::vector<Message> sent;
    bool closed = false, hold = false;

    Pair() { scope = {"lab", "g1"}; }
    QByteArray read(bool state, int count, bool) override
    {
        auto& bytes = state ? control : data;
        std::unique_lock lock(mutex);
        event.wait(lock, [&] { return closed || bytes.size() >= count; });
        if (closed) throw ProtocolError("CLOSED");
        auto result = bytes.first(count);
        bytes.remove(0, count);
        return result;
    }
    void write(const QByteArray& bytes) override
    {
        std::unique_lock lock(mutex);
        sent.push_back(decode(Kind::Action, bytes, scope));
        event.notify_all();
        event.wait(lock, [&] { return !hold || closed; });
        if (closed) throw ProtocolError("CLOSED");
    }
    void cancel() noexcept override
    {
        std::lock_guard lock(mutex);
        closed = true;
        event.notify_all();
    }
    Message at(size_t index)
    {
        std::unique_lock lock(mutex);
        check(event.wait_for(lock, 3s, [&] { return sent.size() > index; }), "missing write");
        return sent.at(index);
    }
    void feed(const QByteArray& bytes, bool state = false)
    {
        std::lock_guard lock(mutex);
        (state ? control : data).append(bytes);
        event.notify_all();
    }
    void receipt(const QString& id, const QString& code)
    {
        feed(encode({Kind::Receipt, id, {{"code", code}}}, scope));
    }
};

struct Results {
    std::mutex mutex;
    std::condition_variable changed;
    QHash<QString, QStringList> values;
    Connection::Reply reply(QString key)
    {
        return [this, key](QString result) {
            std::lock_guard lock(mutex);
            values[key].append(result);
            changed.notify_all();
        };
    }
    void expect(const QString& key, const QString& expected)
    {
        std::unique_lock lock(mutex);
        check(changed.wait_for(lock, 3s, [&] { return values.contains(key); }), "missing event");
        check(values.value(key) == QStringList{expected}, "wrong or duplicate completion");
    }
};

QByteArray sample(const Scope& scope)
{
    const QJsonObject runtime{{"simulated", true}, {"executor", true}, {"broker", false},
        {"elevatedExecutor", false}, {"starting", false}, {"listener", false}, {"hook", false},
        {"source", "lab"}, {"coverage", "none"}, {"paused", false}, {"stopped", false},
        {"confirmed", false}, {"epoch", 1}, {"locked", false}, {"active", 0}, {"queued", 0},
        {"idleSeconds", 30}, {"exclusive", false}, {"canStartBroker", false}, {"audit", true}, {"checkTarget", false}};
    const QJsonObject view{{"sessions", QJsonArray{}}, {"tickets", QJsonArray{}}, {"actors", QJsonArray{}}, {"runtime", runtime}};
    return encode({Kind::State, "attachment", {{"mode", "window"}, {"revision", 5}, {"page", "sessions"},
                   {"focus", false}, {"language", "en"}, {"theme", "dark"}, {"view", view}}}, scope);
}

void routing()
{
    Results log;
    auto link = std::make_unique<Pair>();
    auto& io = *link;
    Connection c(std::move(link));
    c.start([&](QJsonObject state) { log.reply("state")(state.value("page").toString()); },
            [&] { log.reply("end")("closed"); });
    c.send({{"action", "pause"}}, log.reply("slow"));
    const auto first = io.at(0);
    const auto state = sample(io.scope);
    io.feed(state.first(7), true);
    c.send({{"action", "emergency"}}, log.reply("stop"));
    const auto stop = io.at(1);
    io.receipt("unknown", "OK");
    io.receipt(stop.id, "OK");
    log.expect("stop", "OK");
    io.feed(state.sliced(7), true);
    log.expect("state", "sessions");
    c.expire(Connection::Clock::now() + 4min);
    log.expect("slow", "RESULT_UNKNOWN");
    c.send({{"action", "show"}}, log.reply("new"));
    io.receipt(first.id, "OK");
    io.receipt(stop.id, "OK");
    io.receipt(io.at(2).id, "STALE_PANEL");
    log.expect("new", "STALE_PANEL");
    c.send({{"action", "hide"}}, log.reply("pending"));
    io.at(3);
    io.feed(sample({"lab", "g2"}), true);
    log.expect("end", "closed");
    c.stop();
    c.send({{"action", "show"}}, log.reply("replay"));
    log.expect("replay", "DISCONNECTED");
    log.expect("slow", "RESULT_UNKNOWN");
    log.expect("pending", "RESULT_UNKNOWN");
    log.expect("stop", "OK");
    log.expect("state", "sessions");
    check(io.sent.size() == 4, "replayed command");
}

void expireBeforeWrite()
{
    Results log;
    auto link = std::make_unique<Pair>();
    auto& io = *link;
    io.hold = true;
    Connection c(std::move(link));
    c.start([](auto) {}, [] {});
    c.send({{"action", "pause"}}, log.reply("busy"));
    io.at(0);
    c.send({{"action", "resume"}}, log.reply("expired"));
    c.expire(Connection::Clock::now() + 4min);
    log.expect("expired", "RESULT_UNKNOWN");
    c.send({{"action", "show"}}, log.reply("fresh"));
    {
        std::lock_guard lock(io.mutex);
        io.hold = false;
        io.event.notify_all();
    }
    const auto next = io.at(1);
    check(next.body.value("action") == "show", "expired request reached writer");
    io.receipt(next.id, "OK");
    log.expect("fresh", "OK");
    c.stop();
    check(io.sent.size() == 2, "unexpected replay after expiry");
}

void pressure()
{
    Results log;
    auto link = std::make_unique<Pair>();
    auto& io = *link;
    io.hold = true;
    Connection c(std::move(link));
    c.start([](auto) {}, [&] { log.reply("end")("closed"); });
    for (int i = 0; i < 7; ++i) c.send({{"action", "pause"}}, log.reply(QString::number(i)));
    io.at(0);
    c.send({{"action", "pause"}}, log.reply("full"));
    log.expect("full", "BUSY");
    c.send({{"action", "emergency"}}, log.reply("stop"));
    {
        std::lock_guard lock(io.mutex);
        io.hold = false;
        io.event.notify_all();
    }
    check(io.at(1).body.value("action") == "emergency", "urgent write did not take priority");
    io.feed(sample(io.scope).first(6), true);
    io.feed(QByteArray(2, 0));
    c.stop();
    c.stop();
    log.expect("stop", "RESULT_UNKNOWN");
    log.expect("end", "closed");
    for (int i = 0; i < 7; ++i) log.expect(QString::number(i), "RESULT_UNKNOWN");
}
} // namespace

int main(int argc, char** argv)
{
    QCoreApplication app(argc, argv);
    try {
        routing();
        expireBeforeWrite();
        pressure();
        std::cout << "PASS dual streams, deadlines, stale generation, stop priority and terminal cancellation\n";
        return 0;
    } catch (const std::exception& error) {
        std::cerr << "FAIL " << error.what() << '\n';
        return 1;
    }
}
