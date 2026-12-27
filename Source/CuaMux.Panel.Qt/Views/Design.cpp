#include "Design.h"
#include <QApplication>
#include <QFrame>
#include <QPainter>
#include <QStyle>
#include <QTabBar>
#include <QTableWidget>
#include <QHeaderView>
#include <QPushButton>
#include <QStyledItemDelegate>

namespace CuaMux::Panel::Design {
QVBoxLayout* sheet(QBoxLayout* parent, int stretch)
{
    auto surface=new QFrame;
    surface->setProperty("sheet",true);
    auto box=new QVBoxLayout(surface);
    box->setContentsMargins(inset,12,inset,12);
    box->setSpacing(10);
    parent->addWidget(surface,stretch);
    return box;
}

void role(QWidget* widget, const QString& value)
{
    if (widget->property("tone").toString()==value) return;
    widget->setProperty("tone",value);
    if (widget->testAttribute(Qt::WA_WState_Polished)) {
        widget->style()->unpolish(widget);
        widget->style()->polish(widget);
        widget->updateGeometry();
        widget->update();
    }
}

// Keep the actual item text available to the keyboard and screen readers.
// Fall back to native rendering for system contrast and short columns.
namespace {
class StatusDelegate final : public QStyledItemDelegate {
public:
    using QStyledItemDelegate::QStyledItemDelegate;
    void paint(QPainter* painter,const QStyleOptionViewItem& option,const QModelIndex& index) const override
    {
        const auto mark=index.data(statusRole);
        auto s=option;
        initStyleOption(&s,index);
        const int width=s.fontMetrics.horizontalAdvance(s.text)+16;
        const int height=s.fontMetrics.height()+6;
        if(!s.widget || !s.widget->window()->property("ink").isValid() || !mark.isValid() ||
           !(s.state & QStyle::State_Enabled) || s.text.isEmpty() ||
           width+8>s.rect.width() || height+2>s.rect.height()) {
            QStyledItemDelegate::paint(painter,option,index);
            return;
        }
        const bool dark=ink(*s.widget).lightness()>128;
        const auto state=static_cast<Status>(mark.toInt());
        const QColor fg=state==Status::Active ? (dark?"#7ee7c3":"#006449") :
            state==Status::Waiting ? (dark?"#ffd18b":"#825000") : (dark?"#ffb8c3":"#a31b38");
        const QColor bg=state==Status::Active ? (dark?"#15443c":"#dbf6ea") :
            state==Status::Waiting ? (dark?"#503d22":"#fff0d1") : (dark?"#592638":"#ffe4e8");
        const auto caption=s.text;
        s.text.clear();
        s.widget->style()->drawControl(QStyle::CE_ItemViewItem,&s,painter,s.widget);
        const auto rect=QStyle::alignedRect(s.direction,Qt::AlignCenter,QSize(width,height),s.rect);
        painter->save();
        painter->setRenderHint(QPainter::Antialiasing);
        painter->setPen(Qt::NoPen);
        painter->setBrush(bg);
        painter->drawRoundedRect(rect,7,7);
        painter->setFont(s.font);
        painter->setPen(fg);
        painter->drawText(rect,Qt::AlignCenter,caption);
        painter->restore();
    }
};
}

void statusColumn(QTableView* table,int column)
{
    table->setItemDelegateForColumn(column,new StatusDelegate(table));
}

QColor ink(const QWidget& widget,bool accent)
{
    auto top=widget.window();
    const auto selected=top->property(accent?"accent":"ink");
    return selected.isValid()?selected.value<QColor>():top->palette().color(QPalette::WindowText);
}

// Keep the native controls and system colours. The native checked button uses
// a stipple, which can be almost invisible in a Windows contrast theme.
static void contrastSelection(QWidget& host,bool enabled)
{
    if (auto tabs=host.findChild<QTabBar*>("SettingTabs")) {
        tabs->setStyleSheet(enabled?QStringLiteral(R"(
QTabBar::tab { color: palette(window-text); background: palette(window);
    border: 1px solid palette(window-text); padding: 4px 6px; margin-right: 2px; }
QTabBar::tab:selected:enabled { color: palette(highlighted-text); background: palette(highlight);
    border-bottom: 3px solid palette(highlighted-text); padding-bottom: 2px; }
QTabBar::tab:selected:focus { border-top: 1px dotted palette(highlighted-text); }
QTabBar::tab:disabled { color: palette(mid); }
)"):QString());
    }
    if(auto grid=host.findChild<QTableWidget*>("GroupTable")) {
        grid->setStyleSheet(enabled?QStringLiteral(R"(
QTableWidget::item:selected { background: palette(highlight); color: palette(highlighted-text);
    border: 2px solid palette(window-text); }
)"):QString());
        grid->verticalHeader()->setStyleSheet(enabled?QStringLiteral(R"(
QHeaderView::section:checked { background: palette(highlight); color: palette(highlighted-text);
    border: 1px solid palette(window-text); border-left: 3px solid palette(highlighted-text); }
)"):QString());
    }
    for (const auto key:{"ProfilesTab","GroupsTab"}) {
        auto tab=host.findChild<QPushButton*>(key);
        if(!tab) continue;
        tab->setStyleSheet(enabled?QStringLiteral(R"(
QPushButton { padding: 5px 8px; }
QPushButton:checked:enabled { background: palette(highlight); color: palette(highlighted-text);
    border: 1px solid palette(window-text); border-bottom: 3px solid palette(highlighted-text); padding: 4px 7px 2px; }
QPushButton:checked:focus { border-top: 1px dotted palette(highlighted-text); }
)"):QString());
    }
}

void theme(QWidget& host, bool dark, bool contrast)
{
    host.setStyleSheet({});
    host.setProperty("ink",{});
    host.setProperty("accent",{});
    if (contrast) host.setPalette(QPalette());
    contrastSelection(host,contrast);
    if (contrast) return;
    QString skin=QStringLiteral(R"(
QMainWindow, QWidget#Fields, QScrollArea, QStackedWidget { background: @canvas; }
QFrame[sheet="true"], QDialog { background: @paper; }
QFrame[sheet="true"] { border: 1px solid @line; border-radius: @radius; }
QLabel, QCheckBox { color: @ink; }
QLabel[tone="muted"], QLabel#ChangeSummary, QLabel#Environment, QLabel#Feedback { color: @quiet; }
QLabel[tone="section"], QLabel#Summary { font-size: 16px; font-weight: 650; }
QLabel[tone="field"] { font-weight: 600; }
QLabel[tone="metric"] { font-size: 21px; font-weight: 700; }
QLabel#Heading { font-size: 23px; font-weight: 700; }
QLabel#Brand { font-size: 19px; font-weight: 700; }
QLabel#StopHotkey, QLabel#PlanStatus, QLabel#Schedule, QLabel#GroupDetail { color: @accent; font-weight: 600; }
QLabel#Status, QLabel[tone="positive"] { color: @good; font-weight: 650; }
QLabel#Status[alert="true"], QLabel[tone="warning"] { color: @warn; }
QLabel#GrantStatus[notice="true"] { background: @selected; color: @ink; border-left: 4px solid @focus;
    padding: 5px 6px; border-radius: 5px; font-size: 14px; font-weight: 600; }
QLabel#NavCount { background: @selected; color: @accent; font-size: 12px;
    padding: 1px 5px; border-radius: 7px; font-weight: 600; }
QFrame#Separator { background: @line; max-height: 1px; border: none; }
QPushButton { padding: 7px 12px; min-height: 17px; border: 1px solid @line;
    background: @soft; color: @ink; border-radius: 8px; }
QPushButton[tone="primary"], QPushButton:checked, QPushButton#CancelAction, QPushButton#CancelRecovery {
    color: @accent; background: @selected; border-color: @selected; font-weight: 600; }
QPushButton[tone="link"] { background: transparent; color: @accent; padding: 4px 7px; border-color: transparent; }
QPushButton[tone="rail"], QPushButton[tone="slim"] { border: 1px solid transparent;
    background: transparent; padding: 8px; min-height: 19px; text-align: left; }
QPushButton[tone="slim"] { text-align: center; padding: 8px 6px; }
QPushButton[tone="rail"]:checked, QPushButton[tone="slim"]:checked { background: @selected; color: @accent; }
QPushButton#GroupsTab, QPushButton#ProfilesTab { font-weight: 600; padding: 7px 10px; }
QPushButton#ToggleAppearance:checked { background: transparent; color: @ink; }
QPushButton#ToggleRail:checked { background: transparent; }
QPushButton:hover:enabled { color: @ink; background: @hover; border-color: @edge; }
QPushButton:pressed:enabled { background: @selected; border-color: @accent; }
QPushButton:disabled { color: @disabled; background: @soft; }
QPushButton:focus, QPushButton:default, QPushButton[tone="rail"]:focus, QPushButton[tone="slim"]:focus {
    border: 1px solid @focus; }
QPushButton#Emergency, QPushButton#PauseAll { padding: 8px 14px; font-size: 15px; font-weight: 650; }
QPushButton#Emergency:enabled { background: #bf2943; border-color: #bf2943; color: white; }
QPushButton#Emergency:enabled:hover { background: #a21c34; }
QPushButton#Emergency:focus { border: 2px solid @ink; padding: 7px 13px; }
QLineEdit, QSpinBox, QComboBox, QPlainTextEdit { background: @paper; color: @ink; padding: 6px 8px;
    selection-background-color: @selected; selection-color: @ink; border: 1px solid @edge; border-radius: 7px; }
QLineEdit:focus, QSpinBox:focus, QComboBox:focus, QPlainTextEdit:focus { border-color: @focus; }
QLineEdit:disabled, QSpinBox:disabled, QComboBox:disabled { color: @disabled; background: @soft; border-color: @line; }
QComboBox { padding-right: 23px; }
QComboBox::drop-down { subcontrol-position: right center; width: 23px; border: none; }
QComboBox::down-arrow, QSpinBox::down-arrow { image: url(:/Marks/Down.xpm); width: 11px; height: 6px; }
QSpinBox::up-arrow { image: url(:/Marks/Up.xpm); width: 11px; height: 6px; }
QComboBox QAbstractItemView { background: @paper; color: @ink; selection-color: @accent;
    selection-background-color: @selected; border: 1px solid @edge; padding: 3px; outline: none; }
QComboBox QAbstractItemView::item { min-height: 24px; padding: 3px 6px; }
QSpinBox { padding-right: 21px; }
QSpinBox::up-button, QSpinBox::down-button { subcontrol-origin: border; width: 22px; border: none; }
QSpinBox::up-button { subcontrol-position: top right; }
QSpinBox::down-button { subcontrol-position: bottom right; }
QCheckBox::indicator, QTableWidget::indicator {
    width: 15px; height: 15px; border: 1px solid @quiet; border-radius: 4px; background: @paper; }
QCheckBox::indicator:checked, QTableWidget::indicator:checked {
    background: #2261c1; border-color: #2261c1; image: url(:/Marks/Tick.xpm); }
QCheckBox::indicator:disabled:unchecked { background: @line; border-color: @edge; }
QCheckBox::indicator:disabled:checked { background: @disabled; border-color: @disabled; }
QCheckBox::indicator:focus { border-color: @focus; }
QCheckBox::indicator:hover { border-color: @focus; }
QCheckBox { spacing: 7px; }
QCheckBox:disabled { color: @disabled; }
QCheckBox:focus { color: @accent; }
QTabBar::tab { color: @quiet; background: @paper; border: 1px solid @line;
    padding: 7px 10px; margin-right: 4px; border-radius: 8px; }
QTabBar::tab:hover { background: @hover; }
QTabBar::tab:selected { color: @accent; background: @selected; border-color: @edge; font-weight: 600; }
QTabBar:focus::tab:selected { border-color: @focus; }
QTableWidget { background: @paper; color: @ink; border: none; outline: none; gridline-color: @line;
    selection-color: @ink; selection-background-color: @selected; }
QDialog QTableWidget, QTableWidget#GroupTable { border: 1px solid @line; border-radius: 9px; padding: 3px; }
QHeaderView, QHeaderView::section, QTableCornerButton::section { border: none; background: @soft; color: @quiet; }
QHeaderView::section { padding: 7px; border-bottom: 1px solid @line; }
QTableWidget::item { padding: 0 5px; border-bottom: 1px solid @line; }
QTableWidget::item:hover:!selected { background: @hover; }
QTableWidget::item:selected { background: @selected; color: @ink; }
QTableWidget::item:focus { border: 1px solid @focus; }
QScrollBar { background: transparent; border: none; margin: 0; }
QScrollBar:vertical { width: 12px; }
QScrollBar:horizontal { height: 12px; }
QScrollBar::handle { background: @edge; border-radius: 4px; margin: 2px; min-height: 22px; min-width: 22px; }
QScrollBar::handle:hover { background: @quiet; }
QScrollBar::add-line, QScrollBar::sub-line { width: 0; height: 0; border: none; }
QScrollBar::add-page, QScrollBar::sub-page { background: transparent; }
QAbstractScrollArea::corner { background: @paper; }
QMenu { color: @ink; background: @paper; padding: 5px; border: 1px solid @line; }
QMenu::item { padding: 7px 18px; }
QMenu::item:selected { background: @selected; color: @accent; }
QMenu::separator { height: 1px; background: @line; margin: 4px; }
QToolTip { background: @paper; color: @ink; border: 1px solid @edge; padding: 4px; }
)");
    struct Swatch { const char* key; const char* light; const char* dark; };
    constexpr Swatch colors[]={
        {"canvas","#edf4fa","#111822"},{"paper","#ffffff","#1d2736"},
        {"ink","#182e48","#eef4ff"},{"quiet","#455f80","#b7c9e2"},
        {"line","#d8e4f0","#34475e"},{"edge","#a4b9cf","#607998"},
        {"soft","#f4f8fc","#263449"},{"hover","#e6effb","#30455e"},
        {"selected","#daeafe","#233f60"},{"accent","#1956b7","#9acaff"},
        {"focus","#2169db","#88bdff"},{"disabled","#687e95","#91a3bd"},
        {"warn","#b32240","#ff9caa"},{"good","#047962","#61dfb5"}
    };
    QHash<QString,QColor> c;
    for (auto swatch:colors) {
        auto value=dark?swatch.dark:swatch.light;
        c.insert(swatch.key,QColor(value));
        skin.replace("@"+QString(swatch.key),value);
    }
    skin.replace("@radius",QString::number(radius)+"px");
    auto p=qApp->palette();
    p.setColor(QPalette::Base,c["paper"]);
    p.setColor(QPalette::Window,c["canvas"]);
    p.setColor(QPalette::Button,c["soft"]);
    p.setColor(QPalette::Mid,c["line"]);
    p.setColor(QPalette::Highlight,c["selected"]);
    p.setColor(QPalette::Link,c["accent"]);
    for (auto role:{QPalette::Text,QPalette::WindowText,QPalette::ButtonText,QPalette::HighlightedText}) {
        p.setColor(role,c["ink"]);
        p.setColor(QPalette::Disabled,role,c["disabled"]);
    }
    p.setColor(QPalette::PlaceholderText,c["quiet"]);
    host.setProperty("ink",c["ink"]);
    host.setProperty("accent",c["accent"]);
    host.setPalette(p);
    host.setStyleSheet(skin);
}
} // namespace CuaMux::Panel::Design
