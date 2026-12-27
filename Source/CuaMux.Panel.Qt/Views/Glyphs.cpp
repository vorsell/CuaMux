#include "Design.h"
#include <QPainter>
#include <QPainterPath>

namespace CuaMux::Panel::Design {
namespace {
void paint(QPainter& p, const QString& name)
{
    auto line=[&](int x,int y,int a,int b){p.drawLine(x,y,a,b);};
    auto box=[&](int x,int y,int w,int h){p.drawRoundedRect(x,y,w,h,2,2);};
    if (name=="sessions") {
        box(3,4,15,12); box(6,8,15,12);
    } else if (name=="permissions") {
        QPainterPath path;
        path.moveTo(12,2); path.lineTo(21,6); path.cubicTo(21,15,19,18,12,22);
        path.cubicTo(5,18,3,15,3,6); path.closeSubpath(); p.drawPath(path);
        line(8,12,11,15); line(11,15,16,9);
    } else if (name=="runtime") {
        for (int x:{3,14}) for (int y:{3,14}) box(x,y,7,7);
    } else if (name=="settings") {
        p.translate(12,12); p.drawEllipse(QPoint(0,0),3,3);
        for(int i=0;i<8;++i){ line(0,8,0,10);p.rotate(45); }
        p.drawEllipse(QPoint(0,0),8,8);
    } else if (name=="appearance") {
        line(3,7,7,7); line(13,7,21,7); p.drawEllipse(QPoint(10,7),3,3);
        line(3,17,11,17); line(17,17,21,17); p.drawEllipse(QPoint(14,17),3,3);
    } else if (name=="fold" || name=="expand") {
        box(2,4,20,16); line(8,5,8,19);
        int x=name=="fold"?16:13, y=29-x; line(x,9,y,12); line(y,12,x,15);
    } else if (name=="hide") {
        line(4,7,12,15); line(12,15,20,7); line(4,20,20,20);
    } else if (name=="pause") {
        p.fillRect(6,4,4,16,p.pen().color()); p.fillRect(14,4,4,16,p.pen().color());
    } else if (name=="resume") {
        p.drawPolygon(QPolygon({{6,3},{20,12},{6,21}}));
    } else if (name=="emergency") {
        p.drawPolygon(QPolygon({{8,2},{16,2},{22,8},{22,16},{16,22},{8,22},{2,16},{2,8}}));
        p.fillRect(9,9,6,6,p.pen().color());
    } else if (name=="status") {
        line(2,12,7,12); line(7,12,10,4); line(10,4,14,20); line(14,20,17,12); line(17,12,22,12);
    } else if (name=="queue") {
        for(int y:{5,12,19}) {line(3,y,4,y);line(9,y,21,y);}
    } else if (name=="idleTime") {
        p.drawEllipse(QPoint(12,14),8,8);line(9,2,15,2);line(12,14,15,10);line(18,8,20,6);
    } else if (name=="reset") {
        p.drawArc(4,4,16,16,145*16,-290*16);line(4,3,4,9);line(4,9,10,9);
    }
}
}
QIcon glyph(const QString& name, const QColor& ink)
{
    QPixmap pixels(72,72);
    pixels.fill(Qt::transparent);
    QPainter painter(&pixels);
    painter.scale(3,3);
    painter.setRenderHint(QPainter::Antialiasing);
    painter.setPen(QPen(ink,1.9,Qt::SolidLine,Qt::RoundCap,Qt::RoundJoin));
    paint(painter,name);
    painter.end();
    pixels.setDevicePixelRatio(3);
    return QIcon(pixels);
}
} // namespace CuaMux::Panel::Design
