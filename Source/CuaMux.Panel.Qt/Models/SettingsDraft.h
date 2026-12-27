#pragma once
#include <QJsonArray>
#include <QJsonObject>
#include <QHash>
#include <QSet>

namespace CuaMux::Panel {
class SettingsDraft {
    QHash<QString, QString> edits, preferences;
    QSet<QString> conflicts;
    void normalize(const QString& key, QString value);
public:
    QHash<QString, QJsonObject> fields;
    QStringList order, tabs;
    int version = 0;
    bool read(const QJsonObject& settings);
    QString value(const QString& key) const;
    void edit(const QString& key, const QString& value);
    void preference(const QString& key, const QString& v);
    void resetGroup(const QString& group);
    void clear(const QString& tab);
    bool conflict(const QString& key) const { return conflicts.contains(key); }
    int count(const QString& tab) const;
    QString issue(const QString& tab, bool save) const;
    QJsonArray changes(const QString& tab, bool save) const;
};
} // namespace CuaMux::Panel
