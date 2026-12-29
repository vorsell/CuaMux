#include "App/Tray.h"
#include <QCoreApplication>
#include <QMenu>
#include <QSystemTrayIcon>

namespace CuaMux::Panel {
namespace {
class LinuxTray final : public Tray {
    QSystemTrayIcon icon;
    QString current;
public:
    LinuxTray()
    {
        QObject::connect(&icon, &QSystemTrayIcon::activated, &icon, [this](auto reason) {
            if ((reason == QSystemTrayIcon::Trigger || reason == QSystemTrayIcon::DoubleClick) && open) open();
        });
    }
    bool ready() const override
    {
        return icon.isVisible() && !icon.icon().isNull() && QSystemTrayIcon::isSystemTrayAvailable();
    }
    void update(const TrayVisual& visual) override
    {
        if (current != visual.icon) {
            current = visual.icon;
            icon.setIcon(QIcon(QCoreApplication::applicationDirPath() + "/Assets/Icons/" + current + ".ico"));
        }
        if (icon.contextMenu() != menu) icon.setContextMenu(menu);
        if (icon.toolTip() != visual.tip) icon.setToolTip(visual.tip);
        if (!icon.isVisible()) icon.show();
    }
    void remove() override { icon.hide(); }
    // The generic Qt notification API cannot guarantee a silent, cancellable notice.
    bool banner(const QString&) override { return false; }
};
} // namespace

std::unique_ptr<Tray> createTray() { return std::make_unique<LinuxTray>(); }
} // namespace CuaMux::Panel
