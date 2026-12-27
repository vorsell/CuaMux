#pragma once
#include <QByteArray>
#include <QJsonObject>
#include <stdexcept>
#include <functional>

namespace CuaMux::Panel {

struct ProtocolError final : std::runtime_error {
    using std::runtime_error::runtime_error;
};

enum class Kind { Hello, Welcome, Action, Receipt, State };

struct Scope {
    QString instanceId;
    QString generation;
};

struct Message {
    Kind kind;
    QString id; // RPC id, or the attachment id for a state message
    QJsonObject body;
};

// Only the first header may wait for an idle channel. Check lengths before allocating.
// Without an expected receipt id the connection matches the validated id against its pending set.
using ReadExact = std::function<QByteArray(int count, bool firstHeader)>;
Message receive(Kind kind, const ReadExact& read, const Scope& scope, const QString& expectedId = {});

// The transport supplies the trusted scope and one complete message including chunks.
// Requests carry their own id. Replies must match a pending id selected by the caller.
Message decode(Kind kind, QByteArrayView packet, const Scope& scope, const QString& expectedId = {});
QByteArray encode(const Message& message, const Scope& scope);

} // namespace CuaMux::Panel
