#include "SettingsDraft.h"
#include <QRegularExpression>

namespace CuaMux::Panel {
namespace {
bool valid(const QJsonObject& field, const QString& value)
{
    static const QRegularExpression controls(R"([\x00-\x1F\x7F-\x9F])");
    if (value.size() > 1024 || value.contains(controls)) return false;
    if (field["kind"] == "library") return true;
    if (value.trimmed().isEmpty()) return false;
    if (field["kind"] == "number") {
        static const QRegularExpression digits(R"(\A[0-9]+\z)");
        bool ok = false;
        const int n = value.toInt(&ok);
        return ok && digits.match(value).hasMatch() && n >= field["min"].toInt() && n <= field["max"].toInt();
    }
    if (field["key"] == "emergencyStop.hotkey") {
        auto parts = value.toUpper().split('+');
        const auto key = parts.takeLast().trimmed();
        QSet<QString> allowed{"ALT", "CTRL", "SHIFT", "WIN"};
        for (const auto& modifier : parts) if (!allowed.remove(modifier.trimmed())) return false;
        static const QRegularExpression fn(R"(\AF([1-9]|10|11|1[3-9]|2[0-4])\z)");
        static const QRegularExpression other(R"(\A([A-Z0-9]|ESC|PAUSE)\z)");
        return value.size() <= 64 && (fn.match(key).hasMatch() || (!parts.isEmpty() && other.match(key).hasMatch()));
    }
    return true;
}
}

void SettingsDraft::normalize(const QString& key, QString v)
{
    const auto f = fields.value(key);
    if (f["kind"] == "number" && valid(f, v)) v = QString::number(v.toInt());
    if (f["saved"] == v && (f["current"] == v || f["effect"] == "restart")) {
        edits.remove(key);
        preferences.remove(key);
        conflicts.remove(key);
    } else edits.insert(key, v);
}

bool SettingsDraft::read(const QJsonObject& settings)
{
    const int next = settings["version"].toInt();
    if (next <= version) return false;
    version = next;
    const auto old = fields;
    fields.clear();
    tabs.clear();
    order.clear();
    for (auto entry : settings["fields"].toArray()) {
        const auto f = entry.toObject();
        const auto key = f["key"].toString(), tab = f["tab"].toString();
        if (!tabs.contains(tab)) tabs.append(tab);
        fields.insert(key, f);
        order.append(key);
        if (!edits.contains(key)) continue;
        const auto previous = old.value(key);
        const auto v = edits.value(key);
        const bool changed=previous["current"]!=f["current"];
        const bool local=changed && preferences.contains(key) && preferences.take(key)==f["current"].toString();
        if ((previous["saved"] != f["saved"] && f["saved"] != v) ||
            (f["effect"] != "restart" && changed && !local && f["current"] != v))
            conflicts.insert(key);
        normalize(key, v);
    }
    return true;
}

QString SettingsDraft::value(const QString& key) const
{
    return edits.value(key, fields.value(key)["saved"].toString());
}

void SettingsDraft::preference(const QString& key, const QString& v)
{
    if (edits.contains(key) && !v.isEmpty() && fields.value(key)["current"]!=v) preferences[key]=v;
    else preferences.remove(key);
}

void SettingsDraft::edit(const QString& key, const QString& v)
{
    if (!fields.contains(key)) return;
    conflicts.remove(key);
    normalize(key, v);
}

void SettingsDraft::resetGroup(const QString& group)
{
    for (const auto& key : order)
        if (fields.value(key)["group"] == group) edit(key, fields.value(key)["default"].toString());
}

void SettingsDraft::clear(const QString& tab)
{
    for (const auto& key : order) if (fields.value(key)["tab"] == tab) {
        conflicts.remove(key);
        preferences.remove(key);
        edits.remove(key);
    }
}

int SettingsDraft::count(const QString& tab) const
{
    int n = 0;
    for (const auto& key : order) if (fields.value(key)["tab"] == tab && edits.contains(key)) ++n;
    return n;
}

QJsonArray SettingsDraft::changes(const QString& tab, bool save) const
{
    QJsonArray result;
    for (const auto& key : order) {
        const auto f = fields.value(key);
        if (f["tab"] != tab || !edits.contains(key) || (!save && f["effect"] == "restart")) continue;
        if (value(key) != f[save ? "saved" : "current"])
            result.append(QJsonObject{{"key", key}, {"value", value(key)}});
    }
    return result;
}

QString SettingsDraft::issue(const QString& tab, bool save) const
{
    auto edited = [&](const QString& key) {
        const auto f = fields.value(key);
        return f["tab"] == tab && edits.contains(key) && (save || f["effect"] != "restart");
    };
    for (const auto& key : order)
        if (edited(key) && (conflict(key) || !valid(fields.value(key), value(key)))) return key;
    auto next = [&](const QString& key) {
        return edited(key) ? value(key) : fields.value(key)[save ? "saved" : "current"].toString();
    };
    for (auto pair : {std::pair{"elevation.grant.defaultDurationSeconds","elevation.grant.maxSeconds"},
                      std::pair{"elevation.grant.defaultMaxOperations","elevation.grant.maxOperations"},
                      std::pair{"audit.maxFileMiB","audit.maxTotalMiB"}}) {
        if ((edited(pair.first) || edited(pair.second)) && next(pair.first).toInt() > next(pair.second).toInt())
            return edited(pair.first) ? pair.first : pair.second;
    }
    const QString a = "elevation.grant.defaultAbilities", b = "elevation.grant.allowedAbilities";
    if (edited(a) || edited(b)) {
        const auto allowed = next(b).split(',');
        for (const auto& part : next(a).split(',')) if (!allowed.contains(part)) return edited(a) ? a : b;
    }
    return {};
}
} // namespace CuaMux::Panel
