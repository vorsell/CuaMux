#pragma once
#include <QJsonObject>
#include <QMap>

namespace CuaMux::Panel {
class Languages {
    QMap<QString,QJsonObject> packs;
public:
    explicit Languages(const QString& path);
    static const Languages& installed();
    QStringList codes() const;
    QString name(const QString& code) const;
    QString text(const QString& code, const QString& key) const;
};
} // namespace CuaMux::Panel
