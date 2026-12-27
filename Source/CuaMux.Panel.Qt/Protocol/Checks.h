#pragma once
#include "PanelWire.h"

namespace CuaMux::Panel::Detail {

inline void require(bool ok, const char* reason = "INVALID_PARAMS")
{
    if (!ok) throw ProtocolError(reason);
}

const QJsonObject& schema();
QJsonObject readObject(QByteArrayView bytes);
void checkShape(const QJsonValue& value, const QString& type);
void checkId(const QString& id);
void checkCommand(const QJsonObject& body);

} // namespace CuaMux::Panel::Detail
