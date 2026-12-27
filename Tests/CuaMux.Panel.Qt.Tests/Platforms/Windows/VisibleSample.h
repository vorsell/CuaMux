#pragma once
// Real desktop samples from the test process only. No PrintWindow, forced repaints,
// input injection or retained screenshots. GDI coordinates are physical client pixels.
#include <qt_windows.h>
#include <dwmapi.h>
#include <QWindow>
#include <QWidget>
#include <ostream>

namespace {
// Apply only to this disposable application's own dialog, before it is shown.
bool disableTransition(QWidget* popup)
{
    HWND h=reinterpret_cast<HWND>(popup->winId());
    DWORD pid=0;
    BOOL value=TRUE;
    return GetWindowThreadProcessId(h,&pid) && pid==GetCurrentProcessId() &&
           SUCCEEDED(DwmSetWindowAttribute(h,DWMWA_TRANSITIONS_FORCEDISABLED,&value,sizeof(value)));
}

struct Ink {
    bool owned=false;
    int ink[3]{};
    bool hasText() const { return owned && ink[0]>24 && ink[1]>8 && ink[2]>8; }
    friend std::ostream& operator<<(std::ostream& out,const Ink& sample)
    {
        if (!sample.owned) return out<<"unavailable";
        return out<<sample.ink[0]<<","<<sample.ink[1]<<","<<sample.ink[2];
    }
};

bool sampleOwned(QWindow& window,QWidget* field,QRect* result=nullptr)
{
    HWND handle=reinterpret_cast<HWND>(window.winId());
    DWORD pid=0;
    POINT origin{};
    RECT area{};
    if (!window.isExposed() || !field->isVisible() ||
        !GetWindowThreadProcessId(handle,&pid) || pid!=GetCurrentProcessId() ||
        !ClientToScreen(handle,&origin) || !GetClientRect(handle,&area)) return false;
    const auto scale=window.devicePixelRatio();
    const auto offset=field->mapTo(field->window(),QPoint());
    const QRect bounds(QPoint(origin.x,origin.y),QSize(area.right,area.bottom));
    const QRect region(bounds.topLeft()+offset*scale,field->size()*scale);
    if (region.isEmpty() || !bounds.contains(region)) return false;
    for(int x:{region.left(),region.center().x(),region.right()})
        for(int y:{region.top(),region.center().y(),region.bottom()})
            if (GetAncestor(WindowFromPoint({x,y}),GA_ROOT)!=handle) return false;
    if (result) *result=region;
    return true;
}

// Count high-contrast pixels inside the text area, ignoring borders and default-button rings.
int countInk(HDC screen,QRect r)
{
    const int w=r.width(),h=r.height();
    if (w<10 || h<6) return -1;
    BITMAPINFO info{};
    info.bmiHeader.biSize=sizeof(BITMAPINFOHEADER);
    info.bmiHeader.biWidth=w;
    info.bmiHeader.biHeight=-h;
    info.bmiHeader.biPlanes=1;
    info.bmiHeader.biBitCount=32;
    void* data=nullptr;
    HDC copy=CreateCompatibleDC(screen);
    HBITMAP image=CreateDIBSection(screen,&info,DIB_RGB_COLORS,&data,nullptr,0);
    auto previous=copy && image ? SelectObject(copy,image) : nullptr;
    int result=-1;
    if (previous && previous!=HGDI_ERROR && BitBlt(copy,0,0,w,h,screen,r.x(),r.y(),SRCCOPY) && GdiFlush()) {
        auto pixels=static_cast<const unsigned char*>(data);
        auto luminance=[&](int index){
            const auto p=pixels+index*4;
            return (p[0]+2*p[1]+p[2])/4;
        };
        const int bg=luminance(w-1);
        result=0;
        for(int i=0;i<w*h;++i)
            if (std::abs(luminance(i)-bg)>70) ++result;
    }
    if (previous && previous!=HGDI_ERROR) SelectObject(copy,previous);
    if (image) DeleteObject(image);
    if (copy) DeleteDC(copy);
    return result;
}

Ink readInk(QWidget* dialog,QWidget* text,QWidget* cancel,QWidget* confirm)
{
    auto window=dialog->windowHandle();
    if (!window || FAILED(DwmFlush())) return {};
    Ink sample;
    int i=0;
    for(auto field:{text,cancel,confirm}) {
        QRect area;
        if (!sampleOwned(*window,field,&area)) return {};
        const int inset=field==text?1:qRound(5*window->devicePixelRatio());
        HDC screen=GetDC(nullptr);
        if (!screen) return {};
        const int n=countInk(screen,area.adjusted(inset,inset,-inset,-inset));
        ReleaseDC(nullptr,screen);
        if(n<0 || !sampleOwned(*window,field)) return {};
        sample.ink[i++]=n;
    }
    sample.owned=true;
    return sample;
}
} // namespace
