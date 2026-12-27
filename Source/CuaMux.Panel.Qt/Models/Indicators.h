#pragma once
#include "PermissionMatrix.h"

namespace CuaMux::Panel {
struct TrayVisual {
    QString icon, tip;
    int pending;
};
TrayVisual trayVisual(const QJsonObject& view, const Text& t);
QString runState(const QJsonObject& runtime);
QString hotkeyText(const QJsonObject& runtime, const Text& t);
QString planText(const QJsonObject& runtime, const Text& t);
QString remaining(qint64 until);
} // namespace CuaMux::Panel
