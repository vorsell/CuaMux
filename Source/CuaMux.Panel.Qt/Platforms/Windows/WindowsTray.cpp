#include "App/Tray.h"
#include <QCoreApplication>
#include <QMenu>
#include <QTimer>
#include <qt_windows.h>
#include <shellapi.h>

namespace CuaMux::Panel {
namespace {
// A hidden top-level owner also receives TaskbarCreated when the main window is hidden.
class WindowsTray final : public QWidget, public Tray {
    static constexpr UINT Callback=WM_APP+181;
    const UINT taskbarCreated=RegisterWindowMessageW(L"TaskbarCreated");
    HWND owner=nullptr;
    HICON icon=nullptr;
    TrayVisual current{};
    int pixels=0, attempts=0;
    bool desired=false, installed=false;
    QTimer retry;

    NOTIFYICONDATAW data() const
    {
        NOTIFYICONDATAW d{};
        d.cbSize=sizeof(d);
        d.hWnd=owner;
        d.uID=1;
        d.uCallbackMessage=Callback;
        d.hIcon=icon;
        current.tip.left(127).toWCharArray(d.szTip);
        return d;
    }
    void install()
    {
        if (!desired || installed || !icon || retry.isActive() || attempts>=5) return;
        auto d=data();
        d.uFlags=NIF_ICON|NIF_MESSAGE|NIF_TIP;
        installed=Shell_NotifyIconW(NIM_ADD,&d) || Shell_NotifyIconW(NIM_MODIFY,&d);
        if (installed) attempts=0;
        else if (++attempts<5) retry.start();
    }
    void refresh(const TrayVisual& next, bool rescale)
    {
        const int size=rescale || !icon ? GetSystemMetricsForDpi(SM_CYSMICON,GetDpiForSystem()) : pixels;
        const bool replace=!icon || size!=pixels || current.icon!=next.icon;
        if (replace) {
            const auto file=QCoreApplication::applicationDirPath()+"/Assets/Icons/"+next.icon+".ico";
            auto value=static_cast<HICON>(LoadImageW(nullptr,reinterpret_cast<LPCWSTR>(file.utf16()),
                                                    IMAGE_ICON,size,size,LR_LOADFROMFILE));
            if (!value) return;
            if (icon) DestroyIcon(icon);
            icon=value;
            pixels=size;
        }
        const bool changedTip=current.tip!=next.tip;
        current=next;
        if (installed && (replace || changedTip)) {
            auto d=data();
            d.uFlags=NIF_TIP|(replace?NIF_ICON:0);
            if (!Shell_NotifyIconW(NIM_MODIFY,&d)) installed=false;
        }
        install();
    }
    bool banner(const QString& text) override
    {
        auto d=data();
        d.uFlags=NIF_INFO;
        d.dwInfoFlags=NIIF_INFO|NIIF_RESPECT_QUIET_TIME|NIIF_NOSOUND;
        if (!text.isEmpty()) {
            QStringLiteral("CuaMux").toWCharArray(d.szInfoTitle);
            text.left(255).toWCharArray(d.szInfo);
        }
        return Shell_NotifyIconW(NIM_MODIFY,&d)!=FALSE;
    }
    bool nativeEvent(const QByteArray& type, void* message, qintptr* result) override
    {
        const auto m=static_cast<MSG*>(message);
        if (!desired) return QWidget::nativeEvent(type,message,result);
        if (m->message==Callback && m->wParam==1 && installed) {
            switch (LOWORD(m->lParam)) {
            case WM_LBUTTONDBLCLK: case NIN_KEYSELECT: if (open) open(); break;
            case WM_RBUTTONUP:
                if (menu) {
                    SetForegroundWindow(owner);
                    menu->popup(QCursor::pos());
                }
                break;
            case NIN_BALLOONUSERCLICK: follow(); break;
            }
            *result=0;
            return true;
        }
        const bool reset=taskbarCreated && m->message==taskbarCreated;
        if (reset || m->message==WM_SETTINGCHANGE || m->message==WM_DISPLAYCHANGE || m->message==WM_DPICHANGED) {
            if (reset) {
                retry.stop();
                installed=false;
                attempts=0;
            }
            refresh(current,true);
            if (changed) changed();
        }
        return QWidget::nativeEvent(type,message,result);
    }
public:
    WindowsTray() : QWidget(nullptr,Qt::Tool|Qt::FramelessWindowHint)
    {
        setWindowTitle("CuaMux.Tray");
        owner=reinterpret_cast<HWND>(winId());
        retry.setSingleShot(true);
        retry.setInterval(1500);
        connect(&retry,&QTimer::timeout,this,[this] { install(); if (changed) changed(); });
    }
    ~WindowsTray() override { remove(); }
    bool ready() const override { return installed; }
    void update(const TrayVisual& next) override
    {
        desired=true;
        refresh(next,false);
    }
    void remove() override
    {
        retry.stop();
        desired=false;
        notify(0,{});
        if (installed) {
            auto d=data();
            Shell_NotifyIconW(NIM_DELETE,&d);
        }
        installed=false;
        attempts=0;
        if (icon) DestroyIcon(icon);
        icon=nullptr;
    }
};
}
std::unique_ptr<Tray> createTray() { return std::make_unique<WindowsTray>(); }
} // namespace CuaMux::Panel
