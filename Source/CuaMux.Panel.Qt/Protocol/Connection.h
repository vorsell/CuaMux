#pragma once
#include "PanelWire.h"
#include <QHash>
#include <chrono>
#include <condition_variable>
#include <deque>
#include <memory>
#include <mutex>
#include <thread>
#include <vector>

namespace CuaMux::Panel {

// One authenticated pair per generation. cancel() must wake every blocked operation.
struct Link {
    virtual ~Link() = default;
    Scope scope;
    virtual QByteArray read(bool control, int count, bool firstHeader) = 0;
    virtual void write(const QByteArray& bytes) = 0;
    virtual void cancel() noexcept = 0;
};

class Connection final {
public:
    using Clock = std::chrono::steady_clock;
    using Reply = std::function<void(QString)>;
    using DetailedReply = std::function<void(QString, QJsonObject)>;
    void sendDetailed(const QJsonObject& command, DetailedReply reply);
    explicit Connection(std::unique_ptr<Link> link);
    ~Connection();
    // Callbacks run on workers or on the calling thread. The UI posts them to its own event loop.
    void start(std::function<void(QJsonObject)> state, std::function<void()> ended);
    void send(const QJsonObject& command, Reply reply);
    void expire(Clock::time_point now = Clock::now());
    void stop();
private:
    struct Write { QString id; QByteArray bytes; };
    struct Request { Clock::time_point deadline; DetailedReply complete; };
    std::unique_ptr<Link> link;
    std::function<void(QJsonObject)> onState;
    std::function<void()> onEnd;
    std::mutex mutex;
    std::condition_variable ready;
    QHash<QString, Request> pending;
    std::deque<Write> writes;
    std::vector<std::thread> workers;
    bool closed = false;
    void finish();
    void writer();
    void replies();
    void states();
};

} // namespace CuaMux::Panel
