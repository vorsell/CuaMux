#include "SessionsView.h"
#include "Ui.h"
#include "Design.h"
#include "Models/Indicators.h"
#include <limits>
#include <QBoxLayout>
#include <QHeaderView>
#include <QLabel>
#include <QPushButton>
#include <QSignalBlocker>
#include <QTableWidget>

namespace CuaMux::Panel {

SessionsView::SessionsView(QWidget* parent) : QWidget(parent)
{
    auto layout = new QVBoxLayout(this);
    layout->setContentsMargins(0, 0, 0, 0);
    auto card=Design::sheet(layout,1);
    auto bar = new QHBoxLayout;
    summary = new QLabel(this);
    summary->setTextFormat(Qt::PlainText);
    summary->setObjectName("Summary");
    summary->setWordWrap(true);
    bar->addWidget(summary, 1);
    auto sessionButton = [&](const char* name, const char* action) {
        auto button = new QPushButton(this);
        button->setObjectName(name);
        button->setAccessibleIdentifier(name);
        connect(button, &QPushButton::clicked, this, [this, action] {
            const auto id = selectedId();
            if (send && !blocked && !id.isEmpty()) send({{"action", action}, {"session", id}});
        });
        bar->addWidget(button);
        return button;
    };
    pause = sessionButton("SessionPause", "pause");
    resume = sessionButton("SessionResume", "resume");
    release = addButton(bar,"Release",{},this,[this] {
        const auto id=selectedId();
        if (!send || id.isEmpty()) return;
        const int row=selectedRow();
        Review ask(this,translate("release"),translate("releaseAsk")+"\n"+
            table->item(row,0)->text()+" · "+table->item(row,1)->text()+"\n"+table->item(row,2)->text()+" · "+id.left(8));
        if (ask.acceptChanges([this](const QString& k){return translate(qPrintable(k));},translate("release")) &&
            id==selectedId()) send({{"action","release"},{"session",id}});
    });
    card->addLayout(bar);
    table = new QTableWidget(0, 7, this);
    table->setObjectName("SessionList");
    table->setAccessibleIdentifier("SessionList");
    table->setSelectionBehavior(QAbstractItemView::SelectRows);
    table->setSelectionMode(QAbstractItemView::SingleSelection);
    table->setEditTriggers(QAbstractItemView::NoEditTriggers);
    table->setShowGrid(false);
    table->setWordWrap(false);
    table->verticalHeader()->hide();
    table->verticalHeader()->setDefaultSectionSize(42);
    table->horizontalHeader()->setSectionResizeMode(QHeaderView::Interactive);
    table->horizontalHeader()->setSectionResizeMode(2, QHeaderView::Stretch);
    table->horizontalHeader()->setMinimumSectionSize(88);
    table->horizontalHeader()->setDefaultAlignment(Qt::AlignCenter);
    table->setHorizontalScrollMode(QAbstractItemView::ScrollPerPixel);
    table->setColumnWidth(0, 130);
    table->setColumnWidth(1, 96);
    table->setColumnWidth(3, 104);
    table->setColumnWidth(4, 100);
    table->setColumnWidth(5, 92);
    table->setColumnWidth(6, 96);
    Design::statusColumn(table,4);
    connect(table, &QTableWidget::itemSelectionChanged, this, [this] { selection(); });
    card->addWidget(table,1);
}

int SessionsView::selectedRow() const
{
    // UI Automation can select a single cell without moving the keyboard cursor.
    // Use the selection itself and refuse ambiguous selections.
    const auto cells = table->selectionModel()->selectedIndexes();
    if (cells.isEmpty()) return -1;
    const int row = cells.first().row();
    for (const auto& cell : cells) if (cell.row() != row) return -1;
    return row;
}

QString SessionsView::selectedId() const
{
    const auto item = table->item(selectedRow(), 0);
    return item ? item->data(Qt::UserRole).toString() : QString();
}

void SessionsView::selection()
{
    const auto item = table->item(selectedRow(), 0);
    const bool allowed = !blocked && item && !item->data(Qt::UserRole).toString().isEmpty();
    release->setEnabled(item && !item->data(Qt::UserRole).toString().isEmpty());
    pause->setEnabled(allowed && !item->data(Qt::UserRole + 1).toBool());
    resume->setEnabled(allowed && item->data(Qt::UserRole + 1).toBool());
}

void SessionsView::updateRows(const QJsonArray& sessions, bool stopped, bool paused, const Translate& text)
{
    const auto previous = selectedId();
    blocked = stopped;
    translate=text;
    release->setText(text("release"));
    const QSignalBlocker block(table);
    table->setAccessibleName(text("SessionList"));
    table->setHorizontalHeaderLabels({text("owner"), text("context"), text("target"), text("access"), text("status"), text("probe"), text("left")});
    summary->setText(sessions.isEmpty() ? text("emptySessions") :
                     text("activeSessions") + "   " + QString::number(sessions.size()));
    pause->setText(text("sessionPause"));
    resume->setText(text("sessionResume"));
    table->setRowCount(int(sessions.size()));
    int selected = -1;
    for (int index = 0; index < sessions.size(); ++index) {
        const auto row = sessions.at(index).toObject();
        const auto id = row.value("id").toString();
        const bool held = row.value("paused").toBool();
        const auto status = text(stopped ? "stopped" : paused || held ? "paused" : "running");
        const QStringList values{row.value("owner").toString(), row.value("context").toString(),
            row["target"].toString()+(row["pid"].toInt()>0?" · "+QString::number(row["pid"].toInt()):QString()),
            text(qPrintable(row["level"].toString()))+(row["granted"].toBool()?" ✓":""),status,
            row["probe"].toString(),row["expires"].toInteger()==std::numeric_limits<qint64>::max()?
                text("forever"):remaining(row["expires"].toInteger())};
        for (int col = 0; col < values.size(); ++col) {
            auto item = table->item(index, col);
            if (!item) { item = cell({}); table->setItem(index, col, item); }
            if (item->text() != values.at(col)) {
                item->setText(values.at(col));
                item->setToolTip(values.at(col));
            }
        }
        auto mark=stopped?Design::Status::Stopped:(paused || held)?Design::Status::Waiting:Design::Status::Active;
        table->item(index,4)->setData(Design::statusRole,static_cast<int>(mark));
        table->item(index, 0)->setData(Qt::UserRole, id);
        table->item(index, 0)->setData(Qt::UserRole + 1, held);
        if (!previous.isEmpty() && id == previous) selected = index;
    }
    // Never silently retarget a command when a row disappears or the list reorders.
    if (selected < 0) {
        table->clearSelection();
        table->setCurrentCell(-1, -1);
    } else if (selected != selectedRow()) {
        table->setCurrentCell(selected, 0, QItemSelectionModel::ClearAndSelect | QItemSelectionModel::Rows);
    }
    selection();
}

} // namespace CuaMux::Panel
