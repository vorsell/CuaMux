#include "PermissionMatrix.h"

namespace CuaMux::Panel {
QStringList strings(const QJsonArray& array)
{
    QStringList result;
    for (auto k : array) result << k.toString();
    return result;
}

QString groupName(const QJsonObject& group, const Text& t)
{
    const auto name = group["name"].toString();
    return name.isEmpty() ? t("preset." + group["id"].toString()) : name;
}

QString Column::mark(const QSet<QString>& members) const
{
    int n = 0;
    for (const auto& k : keys) if (members.contains(k)) ++n;
    return !n ? "—" : n == keys.size() ? "✓" : QString("%1/%2").arg(n).arg(keys.size());
}

QStringList unassigned(const QJsonObject& doc, const QJsonArray& catalog)
{
    QSet<QString> taken;
    auto add = [&](const QJsonArray& a) { for (auto k : a) taken.insert(k.toString()); };
    add(doc["disabled"].toArray());
    for (auto g : doc["groups"].toArray()) add(g.toObject()["members"].toArray());
    QStringList result;
    for (const auto& k : strings(catalog)) if (!taken.contains(k)) result << k;
    return result;
}

QList<Column> columns(const QJsonObject& doc, const QJsonArray& catalog, const QJsonArray& fields,
                      const Text& t, bool profiles, QString term, bool pending, const QSet<QString>& expanded)
{
    QList<Column> result;
    term = term.trimmed();
    auto matches = [&](const QString& s) { return s.contains(term, Qt::CaseInsensitive); };
    if (profiles) {
        for (auto entry : doc["groups"].toArray()) {
            auto g = entry.toObject();
            auto name = groupName(g, t), id = g["id"].toString();
            if (matches(name)) result.append({id, {}, {}, name, {id}, {}});
        }
        return result;
    }
    const auto keys = pending ? unassigned(doc, catalog) : strings(catalog);
    QSet<QString> visible(keys.begin(), keys.end());
    for (const auto& k : keys)
        if (!k.contains('.') && matches(k + " " + t(k)))
            result.append({k, t("actionPermissions"), {}, t(k), {k}, {}});
    const QStringList verbs{"read", "apply", "save"};
    for (const QString& category : QStringList{"appearance","runtime","behavior","data","safety","identity"}) {
        const auto label = t("category." + category), section = t("settingPermissions");
        const bool detail = expanded.contains(category) || !term.isEmpty();
        QHash<QString, QStringList> grouped;
        for (auto item : fields) {
            const auto f = item.toObject();
            if (f["category"] != category) continue;
            const auto key = f["key"].toString(), title = t("opt." + key);
            QString name = title;
            if (!f["delegable"].toBool()) name += " · " + t("ownerWrites");
            else if (f["effect"] == "restart") name += " · " + t("restartField");
            for (const auto& v : verbs) {
                const auto id = v + "." + key, caption = t("cap." + v);
                if (!visible.contains(id)) continue;
                if (!detail) grouped[v] << id;
                else if (matches(label) || matches(id) || matches(title) || matches(caption))
                    result.append({id, section + " · " + label, name, caption, {id}, category, true});
            }
        }
        for (const auto& v : verbs)
            if (!grouped.value(v).isEmpty())
                result.append({category + ":" + v, section, label, t("cap." + v), grouped.value(v), category});
    }
    return result;
}

QString recommend(const QJsonObject& doc, const QJsonObject& defaults, const QString& key)
{
    QString id;
    for (auto g : defaults["groups"].toArray()) if (g.toObject()["members"].toArray().contains(key)) {
        id = g.toObject()["id"].toString();
        break;
    }
    if (id.isEmpty()) {
        if (key.startsWith("read.")) id = "inspect";
        if (key.startsWith("apply.")) id = "tune";
        if (key.startsWith("save.")) id = "maintain";
    }
    for (auto s : doc["suggestions"].toArray()) if (s.toObject()["category"] == id) {
        id = s.toObject()["group"].toString();
        break;
    }
    for (auto g : doc["groups"].toArray()) if (g.toObject()["id"] == id) return id;
    return {};
}

void moveKeys(QJsonObject& doc, const QStringList& keys, const QString& destination)
{
    auto groups = doc["groups"].toArray();
    auto place = [&](QJsonArray members, bool add) {
        for (const auto& k : keys) {
            const auto i = strings(members).indexOf(k);
            if (add && i < 0) members.append(k);
            if (!add && i >= 0) members.removeAt(i);
        }
        return members;
    };
    for (int i = 0; i < groups.size(); ++i) {
        auto g = groups[i].toObject();
        g["members"] = place(g["members"].toArray(), g["id"] == destination);
        groups[i] = g;
    }
    doc["groups"] = groups;
    doc["disabled"] = place(doc["disabled"].toArray(), destination.isEmpty());
}

void removeRow(QJsonObject& doc, const QString& id, bool profile)
{
    const QString key = profile ? "profiles" : "groups";
    auto rows = doc[key].toArray();
    for (int i = 0; i < rows.size(); ++i) if (rows[i].toObject()["id"] == id) {
        if (!profile) moveKeys(doc, strings(rows[i].toObject()["members"].toArray()), {});
        rows.removeAt(i);
        doc[key] = rows;
        if (profile) {
            if (doc["initialProfile"] == id) doc["initialProfile"] = "";
        } else {
            auto list = doc["profiles"].toArray();
            for (int j = 0; j < list.size(); ++j) {
                auto p = list[j].toObject();
                auto members = p["members"].toArray();
                if (members.contains(id)) members.removeAt(strings(members).indexOf(id));
                p["members"] = members;
                list[j] = p;
            }
            doc["profiles"] = list;
            auto suggestions = doc["suggestions"].toArray();
            for (int j = int(suggestions.size()) - 1; j >= 0; --j)
                if (suggestions[j].toObject()["group"] == id) suggestions.removeAt(j);
            if (doc.contains("suggestions")) doc["suggestions"] = suggestions;
        }
        return;
    }
}

// Show the document delta even if no conversation currently holds a grant.
// Only the Manager calculates the impact on live grants.
QStringList groupDelta(const QJsonObject& before, const QJsonObject& after,
                       const QJsonObject& panel, const Text& t)
{
    QStringList result;
    auto index = [&](const QJsonObject& doc) {
        QHash<QString,QString> map;
        for (const auto& type : {"groups","profiles"}) for (auto v : doc[type].toArray()) {
            auto g = v.toObject();
            auto id = g["id"].toString();
            map.insert(id,groupName(g,t)+" ["+id+"]");
        }
        return map;
    };
    auto previous = index(before), next = index(after);
    auto label = [&](const QJsonObject& doc, const QHash<QString,QString>& names) {
        if (!doc.contains("initialProfile")) return t("legacyPolicy");
        return names.value(doc["initialProfile"].toString(),t("noAutomatic"));
    };
    if (before["initialProfile"]!=after["initialProfile"])
        result << t("initialProfile")+"   "+label(before,previous)+" → "+label(after,next);
    auto compare = [&](const QJsonObject& from, const QJsonObject& to, const QHash<QString,QString>& names,
                       const QString& sign) {
        auto other = index(to);
        for (auto it=names.cbegin(); it!=names.cend(); ++it) {
            if (!other.contains(it.key())) result << sign+it.value();
            else if (sign=="− " && it.value()!=other.value(it.key())) result << it.value()+" → "+other.value(it.key());
        }
        for (auto v : from["suggestions"].toArray()) if (!to["suggestions"].toArray().contains(v)) {
            auto s = v.toObject();
            result << sign+t("recommended")+" · "+s["category"].toString()+" → "+names.value(s["group"].toString());
        }
        for (auto v : from["profiles"].toArray()) {
            auto p=v.toObject();
            QJsonArray members;
            for (auto w : to["profiles"].toArray()) if (w.toObject()["id"]==p["id"])
                members=w.toObject()["members"].toArray();
            for (const auto& id : strings(p["members"].toArray())) if (!members.contains(id))
                result << sign+names.value(p["id"].toString())+" · "+names.value(id);
        }
    };
    compare(before,after,previous,"− ");
    compare(after,before,next,"+ ");
    auto owners = [&](const QJsonObject& doc, const QHash<QString,QString>& names) {
        QHash<QString,QString> byKey;
        for (auto v : doc["groups"].toArray()) {
            auto g=v.toObject();
            for (const auto& key : strings(g["members"].toArray())) byKey[key]=names.value(g["id"].toString());
        }
        for (const auto& key : strings(doc["disabled"].toArray())) byKey[key]=t("disabledGroup");
        return byKey;
    };
    const auto left=owners(before,previous), right=owners(after,next);
    for (const auto& k : strings(panel["catalog"].toArray())) if (left.value(k)!=right.value(k))
        result << k+"   "+left.value(k,t("pendingOnly"))+" → "+right.value(k,t("pendingOnly"));
    if (before["catalogVersion"].toInt()<panel["defaults"].toObject()["catalogVersion"].toInt()) {
        result << t("catalogUpgrade");
        for (auto v : before["archived"].toArray()) result << t("archived")+" · "+v.toObject()["key"].toString();
    }
    return result;
}
} // namespace CuaMux::Panel
