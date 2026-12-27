#include "Checks.h"
#include "Schema.h"
#include <QJsonArray>
#include <QJsonDocument>
#include <limits>

namespace CuaMux::Panel::Detail {

const QJsonObject& schema()
{
    static const auto data = QJsonDocument::fromJson(panelSchema).object();
    require(!data.isEmpty(), "INVALID_SCHEMA");
    return data;
}

namespace {
// QJsonObject alone loses duplicate members. Decode a key before testing uniqueness,
// and parse only signed decimal integers so no protocol number passes through double.
class Reader {
    QByteArrayView input;
    qsizetype pos = 0;

    char peek() const { return pos < input.size() ? input[pos] : '\0'; }
    void spaces()
    {
        while (peek() == ' ' || peek() == '\n' || peek() == '\r' || peek() == '\t') ++pos;
    }
    bool take(char c)
    {
        spaces();
        if (peek() != c) return false;
        ++pos;
        return true;
    }
    QString string()
    {
        require(take('"'), "EXPECTED_STRING");
        const auto start = pos - 1;
        while (pos < input.size()) {
            const auto c = input[pos++];
            require(static_cast<unsigned char>(c) >= 0x20, "INVALID_STRING");
            if (c == '\\') {
                require(pos < input.size(), "INVALID_ESCAPE");
                const auto escaped = input[pos++];
                require(QByteArrayView("\"\\/bfnrtu").contains(escaped), "INVALID_ESCAPE");
            } else if (c == '"') {
                auto s = QJsonValue::fromJson(input.sliced(start, pos - start));
                require(s.isString() && s.toString().isValidUtf16(), "INVALID_STRING");
                return s.toString();
            }
        }
        throw ProtocolError("UNTERMINATED_STRING");
    }
    QJsonValue number()
    {
        const auto start = pos;
        if (peek() == '-') ++pos;
        require(peek() >= '0' && peek() <= '9', "INVALID_NUMBER");
        if (peek() == '0') ++pos;
        else while (peek() >= '0' && peek() <= '9') ++pos;
        bool ok = false;
        const auto n = input.sliced(start, pos - start).toLongLong(&ok, 10);
        require(ok, "INVALID_INTEGER");
        return QJsonValue(n);
    }
    QJsonValue value(int depth)
    {
        spaces();
        if (peek() == '"') return string();
        if (take('{')) {
            require(depth < 24, "DEPTH_LIMIT");
            QJsonObject result;
            if (!take('}')) {
                do {
                    const auto key = string();
                    require(!result.contains(key), "DUPLICATE_KEY");
                    require(take(':'), "EXPECTED_COLON");
                    result.insert(key, value(depth + 1));
                } while (take(','));
                require(take('}'), "INVALID_OBJECT");
            }
            return result;
        }
        if (take('[')) {
            require(depth < 24, "DEPTH_LIMIT");
            QJsonArray result;
            if (!take(']')) {
                do { result.append(value(depth + 1)); } while (take(','));
                require(take(']'), "INVALID_ARRAY");
            }
            return result;
        }
        if (input.sliced(pos).startsWith("true")) { pos += 4; return true; }
        if (input.sliced(pos).startsWith("false")) { pos += 5; return false; }
        if (input.sliced(pos).startsWith("null")) { pos += 4; return QJsonValue(QJsonValue::Null); }
        return number();
    }
public:
    explicit Reader(QByteArrayView bytes) : input(bytes) {}
    QJsonObject read()
    {
        require(input.isValidUtf8(), "INVALID_UTF8");
        const auto result = value(0);
        spaces();
        require(result.isObject() && pos == input.size(), "INVALID_JSON");
        return result.toObject();
    }
};
} // namespace

QJsonObject readObject(QByteArrayView bytes) { return Reader(bytes).read(); }

void checkShape(const QJsonValue& value, const QString& type)
{
    if (type.endsWith('?')) {
        if (!value.isNull()) checkShape(value, type.chopped(1));
    } else if (type.endsWith("[]")) {
        require(value.isArray());
        const auto itemType = type.chopped(2);
        for (const auto& item : value.toArray()) checkShape(item, itemType);
    } else if (type == "bool") require(value.isBool());
    else if (type == "string") require(value.isString() && value.toString().isValidUtf16());
    else if (type == "object") require(value.isObject());
    else if (type == "long" || type == "int") {
        // Two distinct defaults also reject nonintegral values supplied by a caller.
        require(value.isDouble() && value.toInteger(0) == value.toInteger(1));
        if (type == "int") require(value.toInteger() >= std::numeric_limits<qint32>::min() &&
                                   value.toInteger() <= std::numeric_limits<qint32>::max());
    } else {
        static const auto shapes = schema().value("shapes").toObject();
        const auto shape = shapes.value(type);
        if (shape.isArray()) {
            require(value.isString() && shape.toArray().contains(value), "INVALID_ENUM");
            return;
        }
        require(shape.isObject() && value.isObject(), "INVALID_OBJECT");
        const auto fields = shape.toObject();
        const auto object = value.toObject();
        qsizetype matched = 0;
        for (auto it = fields.begin(); it != fields.end(); ++it) {
            const bool optional = it.key().endsWith('?');
            const auto name = optional ? it.key().chopped(1) : it.key();
            const auto field = object.value(name);
            if (field.isUndefined()) require(optional, "MISSING_FIELD");
            else {
                checkShape(field, it.value().toString());
                ++matched;
            }
        }
        require(matched == object.size(), "UNKNOWN_FIELD");
    }
}

} // namespace CuaMux::Panel::Detail
