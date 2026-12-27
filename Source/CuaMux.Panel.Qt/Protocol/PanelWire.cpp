#include "Checks.h"
#include <QJsonDocument>
#include <QtEndian>
#include <algorithm>

namespace CuaMux::Panel {
using namespace Detail;

namespace {
const int maxJson = schema().value("maxJson").toInt();
const int chunkSize = schema().value("chunkSize").toInt();
const int maxAttachment = schema().value("maxAttachment").toInt();
constexpr char json = 1, binary = 2;

QByteArray readFrame(const ReadExact& read, char kind, int limit, bool first)
{
    const auto header = read(5, first);
    require(header.size() == 5, "SHORT_HEADER");
    const auto size = qFromBigEndian<quint32>(header.constData());
    require(size > 1 && size <= quint32(limit + 1) && header[4] == kind, "INVALID_FRAME");
    const auto bytes = read(int(size - 1), false);
    require(bytes.size() == size - 1, "SHORT_FRAME");
    return bytes;
}

void appendFrame(QByteArray& packet, char kind, QByteArrayView bytes)
{
    char prefix[5];
    qToBigEndian(quint32(bytes.size() + 1), prefix);
    prefix[4] = kind;
    packet.append(prefix, 5);
    packet.append(bytes.data(), bytes.size());
}

QJsonObject scopeObject(const Scope& scope)
{
    checkId(scope.instanceId);
    checkId(scope.generation);
    return {{"instanceId", scope.instanceId}, {"generation", scope.generation}};
}

QString method(Kind kind)
{
    if (kind == Kind::Hello) return "hello";
    if (kind == Kind::Action) return "panel.action";
    return {};
}

void checkBody(const Message& message, const Scope& scope)
{
    checkId(message.id);
    const auto& body = message.body;
    switch (message.kind) {
    case Kind::Action:
        checkShape(body, "PanelCommand");
        checkCommand(body);
        break;
    case Kind::Hello: {
        checkShape(body, "Hello");
        const auto version = body.value("version").toObject();
        const auto minor = version.value("minor").toInt();
        require(body.value("channel") == "panel" && body.value("scope").toObject().isEmpty() &&
                version.value("major") == schema().value("version")["major"] && minor >= 0 && minor <= 65535,
                "INVALID_HELLO");
        break;
    }
    case Kind::Welcome:
        checkShape(body, "Welcome");
        require(body.value("scope") == scopeObject(scope) && body.value("channel") == "panel" &&
                body.value("version") == schema().value("version") && body.value("privilege") == "standard",
                "WRONG_PEER");
        break;
    case Kind::Receipt:
        checkShape(body, "PanelReceipt");
        checkId(body.value("code").toString());
        break;
    case Kind::State:
        checkShape(body, "PanelState");
        break;
    default:
        throw ProtocolError("INVALID_KIND");
    }
}

Message readState(const ReadExact& read, const QJsonObject& header, const Scope& scope)
{
    checkShape(header, "PanelFrame");
    require(header.value("scope") == scopeObject(scope), "STALE_PANEL");
    const auto payload = header.value("payload").toObject();
    const auto id = payload.value("attachmentId").toString();
    checkId(id);
    const int length = payload.value("byteLength").toInt();
    require(payload.value("mediaType") == "application/json" && length > 0 && length <= maxAttachment,
            "INVALID_ATTACHMENT");
    QByteArray content;
    content.reserve(length);
    while (content.size() < length) {
        const auto count = std::min(chunkSize, length - int(content.size()));
        const auto bytes = readFrame(read, binary, count, false);
        require(bytes.size() == count, "INVALID_CHUNK");
        content.append(bytes.data(), count);
    }
    return {Kind::State, id, readObject(content)};
}
} // namespace

Message receive(Kind kind, const ReadExact& read, const Scope& scope, const QString& expectedId)
{
    const auto header = readObject(readFrame(read, json, maxJson, true));
    Message message{kind, header.value("id").toString(), {}};
    if (kind == Kind::State) message = readState(read, header, scope);
    else {
        require(header.value("jsonrpc") == "2.0", "INVALID_VERSION");
        if (!method(kind).isEmpty()) {
            checkShape(header, "RpcRequest");
            require(header.value("method") == method(kind), "INVALID_METHOD");
            message.body = header.value("params").toObject();
        } else {
            checkShape(header, "RpcResponse");
            require((message.id == expectedId || (kind == Kind::Receipt && expectedId.isEmpty())) &&
                    header.value("result").isObject() &&
                    !header.value("error").isObject(), "INVALID_REPLY");
            message.body = header.value("result").toObject();
        }
    }
    checkBody(message, scope);
    return message;
}

Message decode(Kind kind, QByteArrayView packet, const Scope& scope, const QString& expectedId)
{
    require(kind != Kind::Receipt || !expectedId.isEmpty(), "INVALID_REPLY");
    auto message = receive(kind, [&](int count, bool) {
        require(packet.size() >= count, "SHORT_FRAME");
        auto bytes = packet.first(count).toByteArray();
        packet.slice(count);
        return bytes;
    }, scope, expectedId);
    require(packet.isEmpty(), "TRAILING_FRAME");
    return message;
}

QByteArray encode(const Message& message, const Scope& scope)
{
    checkBody(message, scope);
    QJsonObject header;
    QByteArray content;
    if (message.kind == Kind::State) {
        content = QJsonDocument(message.body).toJson(QJsonDocument::Compact);
        require(content.size() <= maxAttachment, "ATTACHMENT_LIMIT");
        const QJsonObject payload{{"attachmentId", message.id}, {"mediaType", "application/json"},
                                  {"byteLength", int(content.size())}};
        header = {{"scope", scopeObject(scope)}, {"payload", payload}};
    } else {
        header = {{"jsonrpc", "2.0"}, {"id", message.id}};
        if (const auto name = method(message.kind); !name.isEmpty()) {
            header.insert("method", name);
            header.insert("params", message.body);
        } else header.insert("result", message.body);
    }
    const auto bytes = QJsonDocument(header).toJson(QJsonDocument::Compact);
    require(bytes.size() <= maxJson, "MESSAGE_LIMIT");
    QByteArray packet;
    appendFrame(packet, json, bytes);
    for (int offset = 0; offset < content.size(); offset += chunkSize)
        appendFrame(packet, binary, QByteArrayView(content).sliced(offset, std::min(chunkSize, int(content.size()) - offset)));
    return packet;
}

} // namespace CuaMux::Panel
