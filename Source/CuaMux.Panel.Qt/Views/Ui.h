#pragma once
#include "Models/PermissionMatrix.h"
#include <QBoxLayout>
#include <QComboBox>
#include <QStyledItemDelegate>
#include <QDialog>
#include <QDialogButtonBox>
#include <QPushButton>
#include <QLabel>
#include <QHeaderView>
#include <QTableWidget>
#include <QTimer>

namespace CuaMux::Panel {
using Done = std::function<void(QString, QJsonObject)>;
using Submit = std::function<void(QJsonObject, Done)>;
template<class T> T* named(T* w, const QString& name)
{
    w->setObjectName(name);
    w->setAccessibleIdentifier(name);
    return w;
}
inline QLabel* plain(const QString& value)
{
    auto l = new QLabel(value);
    l->setTextFormat(Qt::PlainText);
    l->setWordWrap(true);
    return l;
}
inline QPushButton* addButton(QBoxLayout* layout, const QString& id, const QString& caption,
                              QObject* owner, std::function<void()> fn)
{
    auto b = named(new QPushButton(caption), id);
    QObject::connect(b, &QPushButton::clicked, owner, std::move(fn));
    layout->addWidget(b);
    return b;
}
inline QTableWidgetItem* cell(const QString& value)
{
    auto item = new QTableWidgetItem(value);
    item->setFlags(Qt::ItemIsSelectable | Qt::ItemIsEnabled);
    item->setTextAlignment(Qt::AlignCenter);
    return item;
}
inline void centerTableChoice(QComboBox* box)
{
    // Use the same item alignment for the selected label and its popup.
    for(int i=0;i<box->count();++i)
        box->setItemData(i,int(Qt::AlignCenter),Qt::TextAlignmentRole);
    box->setItemDelegate(new QStyledItemDelegate(box));
    box->setLabelDrawingMode(QComboBox::LabelDrawingMode::UseDelegate);
}
inline void tableStyle(QTableWidget* grid)
{
    grid->setShowGrid(false);
    grid->setHorizontalScrollMode(QAbstractItemView::ScrollPerPixel);
    grid->setSelectionMode(QAbstractItemView::SingleSelection);
    grid->verticalHeader()->hide();
    grid->horizontalHeader()->setDefaultAlignment(Qt::AlignCenter);
    grid->verticalHeader()->setDefaultAlignment(Qt::AlignCenter);
    grid->verticalHeader()->setDefaultSectionSize(qMax(38,grid->fontMetrics().height()+18));
    grid->horizontalHeader()->setMinimumSectionSize(72);
    grid->horizontalHeader()->setStretchLastSection(true);
}
// Cancel is the default for any mutation. An idle panel push must not rebind an open dialog.
class Review : public QDialog {
    bool refreshConfirmation = false;

    void paintEvent(QPaintEvent* event) override
    {
        QDialog::paintEvent(event);
        if (!refreshConfirmation) return;
        // A simple confirmation may expose only its background on the first frame.
        // Queue one full update, without changing focus or re-entering the event loop.
        refreshConfirmation = false;
        QTimer::singleShot(0, this, [this] { if (isVisible()) update(); });
    }
public:
    QVBoxLayout* box;
    Review(QWidget* parent, const QString& title, const QString& explanation) : QDialog(parent)
    {
        named(this, "ReviewDialog");
        setWindowTitle(title);
        setMinimumWidth(420);
        box = new QVBoxLayout(this);
        box->setContentsMargins(22, 18, 22, 18);
        box->setSpacing(12);
        auto body=named(plain(explanation),"ReviewExplanation");
        body->setMinimumWidth(355);
        box->addWidget(body);
    }
    bool acceptChanges(const Text& t, const QString& caption = {}, QWidget* beforeCancel = nullptr)
    {
        refreshConfirmation = box->count() == 1 && !beforeCancel;
        auto no = named(new QPushButton(t("cancel"),this), "CancelAction");
        auto yes = named(new QPushButton(caption.isEmpty() ? t("confirm") : caption,this), "ConfirmAction");
        no->setMinimumWidth(90);
        yes->setMinimumWidth(90);
        if (beforeCancel) {
            // A native button box can reorder its children on a style change.
            // Keep the grant grid adjacent to Cancel, including after a DPI change.
            auto actions = new QHBoxLayout;
            actions->addStretch();
            actions->addWidget(no);
            actions->addWidget(yes);
            box->addLayout(actions);
            QWidget::setTabOrder({beforeCancel,no,yes});
        } else {
            auto buttons = new QDialogButtonBox;
            buttons->addButton(no,QDialogButtonBox::RejectRole);
            buttons->addButton(yes,QDialogButtonBox::AcceptRole);
            box->addWidget(buttons);
        }
        connect(no, &QPushButton::clicked, this, &QDialog::reject);
        connect(yes, &QPushButton::clicked, this, &QDialog::accept);
        no->setDefault(true);
        no->setFocus();
        return exec() == Accepted;
    }
};
} // namespace CuaMux::Panel
