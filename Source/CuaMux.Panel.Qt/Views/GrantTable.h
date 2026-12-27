#pragma once
#include <QHBoxLayout>
#include <QKeyEvent>
#include <QSpinBox>
#include <QTableWidget>
#include <QStyledItemDelegate>
#include <QStyle>

namespace CuaMux::Panel {
// The first column is a checkbox with no label. Preserve the real model item
// for accessibility, and use the same offset for drawing and mouse hit testing.
class GrantCheck final : public QStyledItemDelegate {
    QStyleOptionViewItem centered(QStyleOptionViewItem option,const QModelIndex& index) const
    {
        initStyleOption(&option,index);
        const auto box=option.widget->style()->subElementRect(QStyle::SE_ItemViewItemCheckIndicator,&option,option.widget);
        option.rect.translate(option.rect.center()-box.center());
        return option;
    }
public:
    using QStyledItemDelegate::QStyledItemDelegate;
    void paint(QPainter* p,const QStyleOptionViewItem& option,const QModelIndex& index) const override
    {
        auto item=centered(option,index);
        auto style=option.widget->style();
        const auto box=style->subElementRect(QStyle::SE_ItemViewItemCheckIndicator,&item,item.widget);
        item.rect=option.rect;
        item.features&=~QStyleOptionViewItem::HasCheckIndicator;
        style->drawControl(QStyle::CE_ItemViewItem,&item,p,item.widget);
        item.rect=box;
        item.state&=~QStyle::State_HasFocus;
        item.state|=item.checkState==Qt::Checked?QStyle::State_On:QStyle::State_Off;
        style->drawPrimitive(QStyle::PE_IndicatorItemViewItemCheck,&item,p,item.widget);
    }
    bool editorEvent(QEvent* event,QAbstractItemModel* model,const QStyleOptionViewItem& option,
                     const QModelIndex& index) override
    {
        return QStyledItemDelegate::editorEvent(event,model,centered(option,index),index);
    }
};

// A focusable widget installed directly on an index takes focus when the
// current column changes. Keep the grid in navigation mode until click or F2.
class GrantEditor final : public QWidget {
    QTableWidget* table;
    int row, column;
public:
    QWidget* control;
    GrantEditor(QTableWidget* grid,int r,int c,QWidget* editor)
        : table(grid),row(r),column(c),control(editor)
    {
        auto layout=new QHBoxLayout(this);
        layout->setContentsMargins(2,2,2,2);
        layout->addWidget(control);
        control->setFocusPolicy(Qt::ClickFocus);
        control->installEventFilter(this);
    }
    bool eventFilter(QObject* watched,QEvent* event) override
    {
        if (watched==control && event->type()==QEvent::FocusIn)
            table->setCurrentCell(row,column);
        if (watched==control && event->type()==QEvent::KeyPress) {
            auto key=static_cast<QKeyEvent*>(event)->key();
            if (key==Qt::Key_Return || key==Qt::Key_Enter || key==Qt::Key_F2) {
                if (auto spin=qobject_cast<QSpinBox*>(control)) spin->interpretText();
                table->setFocus();
                return true;
            }
        }
        return QWidget::eventFilter(watched,event);
    }
};

class GrantTable final : public QTableWidget {
public:
    using QTableWidget::QTableWidget;
    void addEditor(int row,int column,QWidget* control)
    {
        setCellWidget(row,column,new GrantEditor(this,row,column,control));
    }
    QWidget* editorAt(int row,int column) const
    {
        auto wrapper=static_cast<GrantEditor*>(cellWidget(row,column));
        return wrapper ? wrapper->control : nullptr;
    }
protected:
    void keyPressEvent(QKeyEvent* event) override
    {
        if (event->key()==Qt::Key_F2) {
            if (auto editor=editorAt(currentRow(),currentColumn()); editor && editor->isEnabled()) {
                editor->setFocus();
                if (auto spin=qobject_cast<QSpinBox*>(editor)) spin->selectAll();
            }
            return;
        }
        QTableWidget::keyPressEvent(event);
    }
};
} // namespace CuaMux::Panel
