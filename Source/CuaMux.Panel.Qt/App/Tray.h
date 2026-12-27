#pragma once
#include "Models/Indicators.h"
#include <memory>
class QMenu;

namespace CuaMux::Panel {
// The platform surface is responsible only for the shell icon and silent banner.
// Delivery is not a click. Activation can only request navigation from the Manager.
class Tray {
    qint64 delivered=0;
    bool followed=false;
public:
    std::function<void()> open, changed;
    std::function<void(qint64)> clicked;
    QMenu* menu=nullptr;
    virtual ~Tray() = default;
    virtual bool ready() const = 0;
    virtual void update(const TrayVisual& visual) = 0;
    virtual void remove() = 0;
    qint64 notify(qint64 serial,const QString& text)
    {
        if (serial==delivered) return 0;
        if (delivered && ready()) banner({});
        delivered=0;
        followed=false;
        if (serial>0 && ready() && banner(text)) delivered=serial;
        return delivered;
    }
protected:
    virtual bool banner(const QString& text) = 0;
    void follow()
    {
        if (!delivered || followed || !clicked) return;
        followed=true;
        clicked(delivered);
    }
};
std::unique_ptr<Tray> createTray();
} // namespace CuaMux::Panel
