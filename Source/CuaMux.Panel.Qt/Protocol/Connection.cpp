#include "Connection.h"
#include "Checks.h"
#include <QUuid>

namespace CuaMux::Panel {
using namespace std::chrono_literals;

Connection::Connection(std::unique_ptr<Link> io) : link(std::move(io)) {}
Connection::~Connection() { stop(); }

void Connection::start(std::function<void(QJsonObject)> state, std::function<void()> ended)
{
    Detail::require(workers.empty() && !onState && state && ended, "INVALID_START");
    onState = std::move(state);
    onEnd = std::move(ended);
    try {
        for (auto work : {&Connection::writer, &Connection::replies, &Connection::states})
            workers.emplace_back([this, work] {
                try { (this->*work)(); }
                catch (...) { finish(); }
            });
    } catch (...) { stop(); throw; }
}

void Connection::send(const QJsonObject& command, Reply reply)
{
    sendDetailed(command, [done = std::move(reply)](QString code, QJsonObject) { done(code); });
}

void Connection::sendDetailed(const QJsonObject& command, DetailedReply reply)
{
    const bool urgent = command.value("action") == "emergency";
    const auto id = QUuid::createUuid().toString(QUuid::Id128);
    QByteArray bytes;
    try { bytes = encode({Kind::Action, id, command}, link->scope); }
    catch (const ProtocolError&) { reply("INVALID_PARAMS", {}); return; }

    std::unique_lock lock(mutex);
    // Reserve the final slot for stop, even when all normal commands are waiting for receipts.
    if (closed || pending.size() >= (urgent ? 8 : 7)) {
        const auto failure = closed ? "DISCONNECTED" : "BUSY";
        lock.unlock();
        reply(failure, {});
        return;
    }
    pending.insert(id, {Clock::now() + 3min, std::move(reply)});
    Write item{id, std::move(bytes)};
    if (urgent) writes.push_front(std::move(item));
    else writes.push_back(std::move(item));
    lock.unlock();
    ready.notify_one();
}

void Connection::writer()
{
    for (;;) {
        std::unique_lock lock(mutex);
        ready.wait(lock, [this] { return closed || !writes.empty(); });
        if (closed) return;
        auto item = std::move(writes.front());
        writes.pop_front();
        const auto entry = pending.constFind(item.id);
        if (entry == pending.cend() || entry->deadline <= Clock::now()) continue;
        lock.unlock();
        link->write(item.bytes);
    }
}

void Connection::replies()
{
    for (;;) {
        auto reply = receive(Kind::Receipt, [this](int count, bool first) {
            return link->read(false, count, first);
        }, link->scope);
        std::unique_lock lock(mutex);
        if (closed) return;
        auto request = pending.take(reply.id);
        lock.unlock();
        // Duplicate and late receipts can never complete a later request.
        if (request.complete) {
            if (Clock::now() < request.deadline) request.complete(reply.body.value("code").toString(), reply.body);
            else request.complete("RESULT_UNKNOWN", {});
        }
    }
}

void Connection::states()
{
    for (;;) {
        auto state = receive(Kind::State, [this](int count, bool first) {
            return link->read(true, count, first);
        }, link->scope);
        { std::lock_guard lock(mutex); if (closed) return; }
        onState(std::move(state.body));
    }
}

void Connection::expire(Clock::time_point now)
{
    std::vector<DetailedReply> late;
    {
        std::lock_guard lock(mutex);
        for (auto it = pending.begin(); it != pending.end();) {
            if (it->deadline > now) { ++it; continue; }
            late.push_back(std::move(it->complete));
            it = pending.erase(it);
        }
        if (!late.empty()) {
            for (auto it = writes.begin(); it != writes.end();)
                if (!pending.contains(it->id)) it = writes.erase(it); else ++it;
        }
    }
    for (auto& done : late) done("RESULT_UNKNOWN", {});
}

void Connection::finish()
{
    QHash<QString, Request> interrupted;
    {
        std::lock_guard lock(mutex);
        if (closed) return;
        closed = true;
        writes.clear();
        interrupted.swap(pending);
    }
    link->cancel();
    ready.notify_all();
    for (auto& request : interrupted) request.complete("RESULT_UNKNOWN", {});
    if (onEnd) onEnd();
}

void Connection::stop()
{
    finish();
    for (auto& worker : workers) if (worker.joinable()) worker.join();
    workers.clear();
}

} // namespace CuaMux::Panel
