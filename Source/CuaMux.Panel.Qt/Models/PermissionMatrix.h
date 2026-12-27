#pragma once
#include <QJsonObject>
#include <QJsonArray>
#include <QSet>
#include <functional>

namespace CuaMux::Panel {
using Text = std::function<QString(const QString&)>;
struct Column {
    QString id, section, band, caption;
    QStringList keys;
    QString category;
    bool detail=false;
    QString mark(const QSet<QString>& members) const;
};
QStringList strings(const QJsonArray& array);
QString groupName(const QJsonObject& group, const Text& t);
QStringList unassigned(const QJsonObject& doc, const QJsonArray& catalog);
QList<Column> columns(const QJsonObject& doc, const QJsonArray& catalog, const QJsonArray& fields,
                      const Text& t, bool profiles, QString term, bool pending, const QSet<QString>& expanded);
QString recommend(const QJsonObject& doc, const QJsonObject& defaults, const QString& key);
void moveKeys(QJsonObject& doc, const QStringList& keys, const QString& destination);
QStringList groupDelta(const QJsonObject& before, const QJsonObject& after,
                       const QJsonObject& panel, const Text& t);
void removeRow(QJsonObject& doc, const QString& id, bool profile);
} // namespace CuaMux::Panel
