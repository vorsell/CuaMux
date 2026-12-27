#include "GroupView.h"
#include "Design.h"
#include <QPainter>
#include <QScrollBar>
#include <QSignalBlocker>
#include <QStyledItemDelegate>
#include <QWheelEvent>
#include <QUuid>

namespace CuaMux::Panel {
namespace {
QColor divider(QColor text)
{
    text.setAlpha(39);
    return text;
}

// Only paint visible fragments. The caption stays within its clipped band when scrolled.
class Bands final : public QHeaderView {
public:
    QList<Column> cols;
    bool filtering=false;
    explicit Bands(QWidget* parent) : QHeaderView(Qt::Horizontal, parent)
    {
        setSectionsClickable(true);
        // paintEvent fills the entire exposed area before drawing any labels.
        viewport()->setAttribute(Qt::WA_OpaquePaintEvent);
        setSectionResizeMode(QHeaderView::Fixed);
    }
    void paintEvent(QPaintEvent*) override
    {
        QPainter p(viewport());
        const auto rect = viewport()->rect();
        p.fillRect(rect, palette().color(QPalette::Button));
        const auto edge=window()->property("ink").isValid()?divider(palette().color(QPalette::Text)):palette().color(QPalette::Mid);
        const auto selected=window()->palette().color(QPalette::Highlight);
        const auto onSelected=window()->palette().color(QPalette::HighlightedText);
        auto band = [&](int from, int to, int y, int h, const QString& name) {
            const int left=sectionViewportPosition(from);
            const int end=sectionViewportPosition(to)+sectionSize(to);
            if (end<=0 || left>=rect.width()) return;
            const QRect r(left,y,end-left,h);
            const auto& col=cols[from];
            if(col.detail) p.fillRect(r,selected);
            p.setPen(edge);
            p.drawRect(r.adjusted(0,0,-1,-1));
            // Centre merged bands in their visible area. An edge column keeps
            // its own centre as it enters or leaves the viewport.
            const QRect area=(from<to?rect.intersected(r):r).adjusted(4,0,-4,0);
            const bool toggle=!filtering && !col.category.isEmpty() &&
                              (col.detail?y==0:y==height()/3);
            const int gap=toggle?14:0;
            if(area.width()<=gap) return;
            const auto value=fontMetrics().elidedText(name,Qt::ElideRight,area.width()-gap);
            const auto ink=col.detail?onSelected:palette().color(QPalette::Text);
            p.setPen(ink);
            if(toggle) {
                const auto x=area.center().x()-(fontMetrics().horizontalAdvance(value)+gap)/2+5;
                p.save();
                p.setRenderHint(QPainter::Antialiasing);
                p.translate(x,area.center().y());
                if(col.detail) p.rotate(90);
                p.setPen(QPen(ink,1.5,Qt::SolidLine,Qt::RoundCap,Qt::RoundJoin));
                p.drawPolyline(QPolygonF{{-2,-4},{2,0},{-2,4}});
                p.restore();
            }
            p.drawText(area.adjusted(gap,0,0,0),Qt::AlignCenter|Qt::TextSingleLine,value);
        };
        const int h = height()/3;
        for (int i = 0; i < cols.size();) {
            int end = i;
            while (end+1 < cols.size() && cols[end+1].section == cols[i].section) ++end;
            if (!cols[i].section.isEmpty()) band(i, end, 0, h, cols[i].section);
            for (int j = i; j <= end;) {
                int last = j;
                while (last < end && cols[last+1].band == cols[j].band) ++last;
                if (!cols[j].band.isEmpty()) band(j, last, h, h, cols[j].band);
                const int y = cols[j].section.isEmpty() ? 0 : cols[j].band.isEmpty() ? h : h*2;
                for (int k = j; k <= last; ++k) band(k, k, y, height()-y, cols[k].caption);
                j = last+1;
            }
            i = end+1;
        }
    }
};

// A visible matrix contains only centred check marks, counts or dashes.
// Avoid resolving a QSS border and padding for each ordinary cell on every scroll.
// Preserve the native delegate in contrast mode, and let Qt paint interaction backgrounds.
class MarkDelegate final : public QStyledItemDelegate {
public:
    using QStyledItemDelegate::QStyledItemDelegate;
    void paint(QPainter* p,const QStyleOptionViewItem& option,const QModelIndex& index) const override
    {
        if(!option.widget || !(option.state & QStyle::State_Enabled) ||
            !option.widget->window()->property("ink").isValid()) {
            QStyledItemDelegate::paint(p,option,index);
            return;
        }
        const auto text=index.data().toString();
        p->save();
        auto foreground=option.palette.text().color();
        if(option.state & (QStyle::State_HasFocus|QStyle::State_Selected|QStyle::State_MouseOver)) {
            auto background=option;
            initStyleOption(&background,index);
            background.text.clear();
            option.widget->style()->drawControl(QStyle::CE_ItemViewItem,&background,p,option.widget);
        } else {
            p->fillRect(option.rect,option.palette.base());
            p->setPen(divider(foreground));
            p->drawLine(option.rect.bottomLeft(),option.rect.bottomRight());
        }
        if(!text.isEmpty()) {
            auto font=option.font;
            if(text=="—") foreground.setAlpha(165);
            else {
                font.setWeight(QFont::DemiBold);
                if(text=="✓") {
                    foreground=Design::ink(*option.widget,true);
                    font.setPixelSize(qBound(1,option.fontMetrics.height()+2,qMax(1,option.rect.height()-4)));
                }
            }
            p->setFont(font);
            p->setPen(foreground);
            p->drawText(option.rect,Qt::AlignCenter|Qt::TextSingleLine,text);
        }
        p->restore();
    }
};

class Matrix final : public QTableWidget {
public:
    std::function<void(bool)> activate;
    void scrollContentsBy(int dx,int dy) override
    {
        QTableWidget::scrollContentsBy(dx,dy);
        // Qt can scroll the existing header bitmap and paint only the exposed strip.
        // Merged captions are positioned relative to the visible band, so repaint
        // the header viewport after the offset changes. Leave body scrolling alone.
        if(dx) horizontalHeader()->viewport()->update();
    }
    void keyPressEvent(QKeyEvent* e) override
    {
        if (e->key() == Qt::Key_Space || e->key() == Qt::Key_Return || e->key() == Qt::Key_Enter) {
            if (!e->isAutoRepeat()) activate(e->modifiers().testFlag(Qt::ControlModifier));
            return;
        }
        if (e->key() == Qt::Key_Tab || e->key() == Qt::Key_Backtab) {
            focusNextPrevChild(e->key() == Qt::Key_Tab && !(e->modifiers() & Qt::ShiftModifier));
            return;
        }
        QTableWidget::keyPressEvent(e);
    }
    void wheelEvent(QWheelEvent* e) override
    {
        if (!verticalScrollBar()->maximum() && horizontalScrollBar()->maximum() && e->angleDelta().y()) {
            auto s = horizontalScrollBar();
            s->setValue(s->value() - e->angleDelta().y());
            e->accept();
        } else QTableWidget::wheelEvent(e);
    }
};
}

GroupView::GroupView(Text tr, Submit send) : t(std::move(tr)), submit(std::move(send))
{
    auto root = new QVBoxLayout(this);
    root->setContentsMargins(0,0,0,0);
    auto layout=Design::sheet(root,1);
    auto bar = new QHBoxLayout;
    auto add = [&](const QString& key, auto fn) {
        auto b = addButton(bar, key, t(key), this, fn);
        buttons << b;
        return b;
    };
    add("ProfilesTab", [this]{ profiles = true; rebuild(); })->setCheckable(true);
    add("GroupsTab", [this]{ profiles = false; rebuild(); })->setCheckable(true);
    filter = named(new QLineEdit, "GroupSearch");
    bar->addWidget(filter,1);
    pending = named(new QCheckBox, "PendingOnly");
    hideEmpty = named(new QCheckBox, "HideEmpty");
    bar->addWidget(pending);
    bar->addWidget(hideEmpty);
    expand = add("expandSettings", [this] {
        if (expanded.isEmpty()) for (auto f : fields) expanded.insert(f.toObject()["category"].toString());
        else expanded.clear();
        rebuild();
    });
    initial = named(new QComboBox, "InitialProfile");
    bar->addWidget(initial);
    layout->addLayout(bar);
    layout->addWidget(hint = plain({}));
    auto table = named(new Matrix, "GroupTable");
    grid = table;
    tableStyle(grid);
    grid->setItemDelegate(new MarkDelegate(grid));
    grid->setTabKeyNavigation(false);
    grid->verticalHeader()->setMaximumSectionSize(240);
    grid->setHorizontalHeader(new Bands(grid));
    grid->verticalHeader()->show();
    // Marks are single-line. Measuring every cell for row height is costly on a wide matrix.
    grid->verticalHeader()->setSectionResizeMode(QHeaderView::Fixed);
    grid->verticalHeader()->setDefaultSectionSize(qMax(36,fontMetrics().height()+14));
    grid->setWordWrap(false);
    grid->verticalHeader()->setSectionsClickable(true);
    grid->setCornerButtonEnabled(false);
    layout->addWidget(grid,1);
    layout->addWidget(details = named(plain({}), "GroupDetail"));
    bar = new QHBoxLayout;
    add("newGroup", [this]{ editRow(true); });
    rename = add("renameGroup", [this]{ editRow(false); });
    remove = add("deleteGroup", [this]{ eraseRow(); });
    batch = add("batchPending", [this]{ batchPending(); });
    add("recommendations", [this]{ suggestions(); });
    bar->addStretch();
    add("resetTemplate", [this]{
        Review ask(this, t("resetTemplate"), t("resetHint"));
        if (!ask.acceptChanges(t)) return;
        const auto defaults = panel["defaults"].toObject();
        for (const auto& k : {"groups","profiles","disabled","initialProfile","suggestions"})
            doc[k] = defaults.value(k);
        rebuild();
    });
    save = add("previewGroups", [this]{ preview(); });
    Design::role(save,"primary");
    Design::role(hint,"muted");
    layout->addLayout(bar);
    connect(initial, &QComboBox::activated, this, [this](int index) {
        if (index == 0) doc.remove("initialProfile");
        else doc["initialProfile"] = initial->itemData(index).toString();
        status();
    });
    connect(filter, &QLineEdit::textChanged, this, [this]{ rebuild(); });
    connect(pending, &QCheckBox::toggled, this, [this]{ rebuild(); });
    connect(hideEmpty, &QCheckBox::toggled, this, [this]{ rebuild(); });
    connect(grid, &QTableWidget::currentCellChanged, this, [this]{ status(); });
    connect(grid, &QTableWidget::cellClicked, this, [this](int r,int c){ toggle(r,c); });
    connect(grid->horizontalHeader(), &QHeaderView::sectionClicked, this, [this](int c){ toggleCategory(c); });
    connect(grid->verticalHeader(), &QHeaderView::sectionClicked, this, [this](int r) {
        grid->setCurrentCell(r, qMax(0,grid->currentColumn()));
        grid->selectRow(r);
    });
    table->activate = [this](bool header) {
        if (header) toggleCategory(grid->currentColumn());
        else toggle(grid->currentRow(),grid->currentColumn());
    };
}

QJsonArray GroupView::rows() const { return doc[profiles ? "profiles" : "groups"].toArray(); }
bool GroupView::dirty() const { return doc != base; }
void GroupView::resetDraft()
{
    conflict = false;
    doc = base = panel["document"].toObject();
    rebuild();
}

void GroupView::updateState(const QJsonObject& state, bool translated)
{
    const auto view = state["view"].toObject();
    actors = view["actors"].toArray();
    epoch = view["runtime"].toObject()["epoch"].toInt();
    const auto next = state["groups"].toObject();
    const auto all = state["settings"].toObject()["fields"].toArray();
    if (!all.isEmpty() && fields != all) { fields = all; translated = true; }
    if (!next.isEmpty() && panel != next) {
        panel = next;
        auto fresh = next["document"].toObject();
        auto same = fresh;
        same["revision"] = doc.value("revision");
        if (fresh["catalogVersion"] == next["defaults"].toObject()["catalogVersion"])
            same["catalogVersion"] = doc.value("catalogVersion");
        if (!dirty() || same == doc) {
            doc = base = fresh;
            conflict = false;
        } else if (fresh != base) conflict = true;
        translated = true;
    }
    if (translated && !panel.isEmpty()) rebuild();
}

void GroupView::rebuild()
{
    const QSignalBlocker guard(grid);
    const int x = grid->horizontalScrollBar()->value();
    auto row = grid->currentRow(), col = grid->currentColumn();
    const auto selectedId = row>=0 && grid->verticalHeaderItem(row) ? grid->verticalHeaderItem(row)->data(Qt::UserRole).toString() : QString();
    for (auto b : buttons) b->setText(t(b->objectName()));
    buttons[0]->setChecked(profiles);
    buttons[1]->setChecked(!profiles);
    filter->setPlaceholderText(t("groupSearch"));
    filter->setAccessibleName(t("groupSearch"));
    pending->setText(t("pendingOnly"));
    hideEmpty->setText(t("hideEmpty"));
    pending->setVisible(!profiles);
    expand->setVisible(!profiles);
    expand->setEnabled(filter->text().trimmed().isEmpty());
    expand->setText(t(expanded.isEmpty() ? "expandSettings" : "collapseSettings"));
    initial->setVisible(profiles);
    initial->setAccessibleName(t("initialProfile"));
    initial->setToolTip(t("initialHint"));
    initial->clear();
    initial->addItem(t("legacyPolicy"));
    initial->addItem(t("noAutomatic"), "");
    for (auto p : doc["profiles"].toArray()) initial->addItem(groupName(p.toObject(),t),p.toObject()["id"].toString());
    initial->setCurrentIndex(doc.contains("initialProfile") ? initial->findData(doc["initialProfile"].toString()) : 0);
    const auto catalog = panel["catalog"].toArray();
    cols = columns(doc, catalog, fields, t, profiles, filter->text(), pending->isChecked(), expanded);
    auto list = rows();
    auto free = unassigned(doc, catalog);
    batch->setEnabled(!free.isEmpty());
    batch->setText(t("batchPending") + " " + QString::number(free.size()));
    if (!profiles) {
        list.append(QJsonObject{{"id",":disabled"},{"name",t("disabledGroup")},{"members",doc["disabled"]}});
        list.append(QJsonObject{{"id",":pending"},{"name",t("pendingOnly")},{"members",QJsonArray::fromStringList(free)}});
    }
    auto header = static_cast<Bands*>(grid->horizontalHeader());
    grid->setUpdatesEnabled(false);
    grid->setRowCount(0);
    grid->clear();
    grid->setColumnCount(int(cols.size()));
    grid->setRowCount(int(list.size()));
    grid->setAccessibleName(t("GroupTable"));
    grid->setAccessibleDescription(t("matrixNav"));
    header->cols = cols;
    header->filtering=!filter->text().trimmed().isEmpty();
    header->setFixedHeight((profiles ? 1 : 3)*(fontMetrics().height()+10));
    for (int c = 0; c < cols.size(); ++c) {
        const auto& item = cols[c];
        auto h = cell(item.band + " " + item.caption);
        h->setToolTip(item.section + " " + h->text() + "\n" + item.keys.join(", "));
        grid->setHorizontalHeaderItem(c,h);
        grid->setColumnWidth(c,qBound(98,fontMetrics().horizontalAdvance(item.caption)+32,260));
    }
    for (int r = 0; r < list.size(); ++r) {
        const auto g = list[r].toObject();
        const auto name = groupName(g,t), id = g["id"].toString();
        if (id == selectedId) row = r;
        auto h = cell(name);
        h->setToolTip(name+" · "+id);
        h->setData(Qt::UserRole,id);
        grid->setVerticalHeaderItem(r,h);
        const auto members = strings(g["members"].toArray());
        QSet<QString> set(members.begin(),members.end());
        for (int c = 0; c < cols.size(); ++c) {
            const auto& item = cols[c];
            auto mark = item.mark(set);
            auto v = cell(hideEmpty->isChecked() && mark == "—" ? "" : mark);
            v->setData(Qt::AccessibleTextRole, name + " " + item.band + " " + item.caption + " " + mark);
            v->setToolTip(item.keys.join(", "));
            grid->setItem(r,c,v);
        }
    }
    if (grid->rowCount() && grid->columnCount()) grid->setCurrentCell(qBound(0,row,grid->rowCount()-1),qBound(0,col,grid->columnCount()-1));
    grid->horizontalScrollBar()->setValue(x);
    grid->setUpdatesEnabled(true);
    status();
}

void GroupView::status()
{
    const auto r = grid->currentRow(), c = grid->currentColumn();
    rename->setEnabled(r >= 0 && r < rows().size());
    remove->setEnabled(rename->isEnabled());
    save->setEnabled(!sending && !conflict && dirty() && panel["previewVersion"].toInt() == 1);
    hint->setText(panel["previewVersion"].toInt() != 1 ? t("noPreview") : conflict ? t("settingsConflict") : t(profiles ? "profileHint" : "groupHint"));
    details->setText(r>=0 && c>=0 && grid->item(r,c) ? grid->item(r,c)->data(Qt::AccessibleTextRole).toString() : t("none"));
    const bool modified = dirty();
    if (modified != notifiedDirty) {
        notifiedDirty = modified;
        if (dirtyChanged) dirtyChanged();
    }
    if (modified) details->setText(details->text() + "   ·   " + t("dirtyDraft"));
}

void GroupView::toggleCategory(int c)
{
    if (c < 0 || c >= cols.size() || !filter->text().trimmed().isEmpty()) return;
    auto id = cols[c].category;
    if (id.isEmpty()) return;
    if (!expanded.remove(id)) expanded.insert(id);
    rebuild();
}

void GroupView::toggle(int r, int c)
{
    if (r < 0 || c < 0 || c >= cols.size() || r >= grid->rowCount()) return;
    auto list = rows();
    if (profiles) {
        auto p = list[r].toObject();
        auto members = strings(p["members"].toArray());
        if (!members.removeOne(cols[c].id)) members << cols[c].id;
        p["members"] = QJsonArray::fromStringList(members);
        list[r] = p;
        doc["profiles"] = list;
    } else {
        if (r > list.size()) return;
        QString id = r == list.size() ? QString() : list[r].toObject()["id"].toString();
        const auto keys = cols[c].keys;
        if (!id.isEmpty() && grid->item(r,c)->text() == "✓") id.clear();
        moveKeys(doc,keys,id);
    }
    rebuild();
}

void GroupView::editRow(bool create)
{
    auto list = rows();
    const auto r = grid->currentRow();
    if (!create && (r < 0 || r >= list.size())) return;
    QJsonObject row = create ? QJsonObject{{"id", "g"+QUuid::createUuid().toString(QUuid::Id128)},
                                          {"members",QJsonArray{}}} : list[r].toObject();
    Review ask(this,t(create ? "newGroup" : "renameGroup"),t("name"));
    auto input = named(new QLineEdit, "GroupName");
    input->setMaxLength(64);
    input->setAccessibleName(t("name"));
    if (!create) input->setText(groupName(row,t));
    input->selectAll();
    ask.box->addWidget(input);
    connect(input,&QLineEdit::returnPressed,&ask,&QDialog::accept);
    if (!ask.acceptChanges(t) || input->text().trimmed().isEmpty() || rows() != list) return;
    row["name"] = input->text().trimmed();
    if (create) list.append(row); else list[r] = row;
    doc[profiles ? "profiles" : "groups"] = list;
    rebuild();
}

void GroupView::eraseRow()
{
    const auto r = grid->currentRow();
    auto list = rows();
    if (r < 0 || r >= list.size()) return;
    Review ask(this,t("deleteGroup"),groupName(list[r].toObject(),t) + "\n" + t("deleteGroupAsk"));
    if (!ask.acceptChanges(t) || list != rows()) return;
    removeRow(doc,list[r].toObject()["id"].toString(),profiles);
    rebuild();
}
} // namespace CuaMux::Panel
