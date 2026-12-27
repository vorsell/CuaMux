#include "GroupView.h"
#include <QDateTime>
#include <QPlainTextEdit>
#include <QScrollArea>
#include <QSignalBlocker>

namespace CuaMux::Panel {
void GroupView::suggestions()
{
    const auto before = doc;
    Review ask(this,t("recommendations"),t("recommendHint"));
    const auto defaults = panel["defaults"].toObject()["groups"].toArray();
    auto gridView = new QTableWidget(int(defaults.size()),2);
    tableStyle(gridView);
    gridView->setHorizontalHeaderLabels({t("GroupsTab"),t("recommended")});
    gridView->setColumnWidth(0,200);
    gridView->setMinimumSize(510,340);
    ask.box->addWidget(gridView);
    for (int i=0; i<defaults.size(); ++i) {
        const auto g = defaults[i].toObject();
        const auto title = groupName(g,t);
        gridView->setItem(i,0,cell(title));
        auto choice = new QComboBox;
        choice->setAccessibleName(title);
        choice->addItem(t("useDefault"),"");
        for (auto p : doc["groups"].toArray()) choice->addItem(groupName(p.toObject(),t),p.toObject()["id"].toString());
        for (auto v : doc["suggestions"].toArray()) if (v.toObject()["category"] == g["id"])
            choice->setCurrentIndex(choice->findData(v.toObject()["group"].toString()));
        centerTableChoice(choice);
        gridView->setCellWidget(i,1,choice);
    }
    if (!ask.acceptChanges(t) || before != doc) return;
    QJsonArray choices;
    for (int i=0; i<defaults.size(); ++i) {
        auto choice = static_cast<QComboBox*>(gridView->cellWidget(i,1));
        if (choice->currentIndex()>0)
            choices.append(QJsonObject{{"category",defaults[i].toObject()["id"]},{"group",choice->currentData().toString()}});
    }
    if (choices.isEmpty()) doc.remove("suggestions"); else doc["suggestions"] = choices;
    status();
}

void GroupView::batchPending()
{
    const auto before = doc;
    const auto defaults = panel["defaults"].toObject();
    const auto keys = unassigned(doc,panel["catalog"].toArray());
    Review ask(this,t("batchPending"),t("batchHint"));
    auto all = named(new QCheckBox(t("selectAll")), "SelectAll");
    auto list = named(new QTableWidget(int(keys.size()),2), "PendingTable");
    list->setAccessibleName(t("PendingTable"));
    tableStyle(list);
    list->setHorizontalHeaderLabels({t("permission"),t("recommended")});
    list->setColumnWidth(0,385);
    list->setMinimumSize(655,315);
    QStringList targets;
    QHash<QString,QString> names;
    for (auto p : doc["groups"].toArray()) names.insert(p.toObject()["id"].toString(),groupName(p.toObject(),t));
    for (int i=0; i<keys.size(); ++i) {
        auto entry = cell(keys[i]);
        entry->setFlags(entry->flags() | Qt::ItemIsUserCheckable);
        entry->setCheckState(Qt::Unchecked);
        list->setItem(i,0,entry);
        targets << recommend(doc,defaults,keys[i]);
        list->setItem(i,1,cell(names.value(targets.last(),t("none"))));
    }
    connect(all,&QCheckBox::toggled,list,[list](bool checked){
        const QSignalBlocker guard(list);
        for (int i=0; i<list->rowCount(); ++i)
            list->item(i,0)->setCheckState(checked ? Qt::Checked : Qt::Unchecked);
    });
    connect(list,&QTableWidget::itemChanged,all,[list,all](QTableWidgetItem* item){
        if (item->column()!=0) return;
        const QSignalBlocker guard(all);
        bool full=true;
        for (int i=0; i<list->rowCount(); ++i) if (list->item(i,0)->checkState()!=Qt::Checked) { full=false; break; }
        all->setChecked(full);
    });
    auto destination = named(new QComboBox,"BatchDestination");
    destination->setAccessibleName(t("batchDestination"));
    destination->addItem(t("useSuggestions"));
    destination->addItem(t("disabledGroup"),"");
    for (auto p : doc["groups"].toArray()) destination->addItem(groupName(p.toObject(),t),p.toObject()["id"].toString());
    ask.box->addWidget(all);
    ask.box->addWidget(list,1);
    ask.box->addWidget(destination);
    if (!ask.acceptChanges(t) || before != doc) return;
    QHash<QString,QStringList> byGroup;
    for (int i=0; i<keys.size(); ++i) {
        if (list->item(i,0)->checkState()!=Qt::Checked) continue;
        if (destination->currentIndex()==0 && targets[i].isEmpty()) continue;
        auto id = destination->currentIndex()==0 ? targets[i] : destination->currentData().toString();
        byGroup[id] << keys[i];
    }
    for (auto it=byGroup.cbegin(); it!=byGroup.cend(); ++it) moveKeys(doc,it.value(),it.key());
    rebuild();
}

void GroupView::preview()
{
    if (!save->isEnabled()) return;
    sending = true;
    status();
    const auto draft = doc;
    submit({{"action","previewGroups"},{"groups",draft}},[this,draft,stamp=epoch](QString code,QJsonObject reply){
        sending = false;
        status();
        if (code!="OK") return;
        if (!reply["projection"].isArray()) { hint->setText(t("noPreview")); return; }
        if (doc!=draft || conflict || stamp!=epoch || !isVisible() || !isEnabled()) {
            hint->setText(t("staleEdit"));
            return;
        }
        review(draft,reply["projection"].toArray());
    });
}

void GroupView::review(const QJsonObject& draft, const QJsonArray& impacts)
{
    Review ask(this,t("previewGroups"),t("expansionHint"));
    auto changes = named(new QPlainTextEdit(groupDelta(base,draft,panel,t).join('\n')),"GroupChanges");
    changes->setReadOnly(true);
    changes->setAccessibleName(t("diffSummary"));
    changes->setMaximumHeight(155);
    ask.box->addWidget(changes);
    auto area = new QScrollArea;
    auto body = new QWidget;
    auto layout = new QVBoxLayout(body);
    area->setWidgetResizable(true);
    area->setMinimumSize(575,255);
    area->setWidget(body);
    ask.box->addWidget(area,1);
    QList<std::pair<QCheckBox*,QJsonObject>> opt;
    if (impacts.isEmpty()) layout->addWidget(named(plain(t("noImpact")),"NoImpact"));
    for (auto v : impacts) {
        const auto row = v.toObject();
        const auto id = row["actor"].toString();
        QString title = id;
        for (auto a : actors) if (a.toObject()["id"] == id) title.prepend(a.toObject()["name"].toString()+" · ");
        layout->addWidget(plain(title));
        QStringList lines;
        for (const QString& key : QStringList{"lost","changed","optional"}) {
            const auto items = row[key].toArray();
            if (items.isEmpty()) continue;
            lines << t(key+"Keys");
            for (auto part : items) {
                const auto item = part.toObject();
                auto until = item["until"].toInteger();
                const QString expiry = until > 253402300799999LL ? t("forever") :
                    QDateTime::fromMSecsSinceEpoch(until).toString("yyyy-MM-dd HH:mm:ss");
                lines << item["key"].toString()+"  ·  "+item["session"].toString(t("global"))+"  ·  "+expiry;
            }
        }
        auto list = named(new QPlainTextEdit(lines.join('\n')),"Impact."+id);
        list->setReadOnly(true);
        list->setAccessibleName(title);
        list->setFixedHeight(qBound(84, int(lines.size())*25,195));
        layout->addWidget(list);
        if (!row["optional"].toArray().isEmpty()) {
            auto b = named(new QCheckBox(t("expandNow")), "Expand."+id);
            b->setAccessibleName(t("expandNow")+" "+title);
            layout->addWidget(b);
            opt.append({b,QJsonObject{{"actor",id},{"version",row["version"]}}});
        }
    }
    layout->addStretch();
    const auto stamp = epoch;
    if (!ask.acceptChanges(t,t("saveSettings"))) return;
    if (doc!=draft || conflict || epoch!=stamp || !isEnabled()) { hint->setText(t("staleEdit")); return; }
    for (auto v : impacts) {
        auto row=v.toObject();
        bool fresh=false;
        for (auto a : actors) if (a.toObject()["id"]==row["actor"] && a.toObject()["version"]==row["version"]) {
            fresh=true;
            break;
        }
        if (!fresh) { hint->setText(t("groupExpired")); return; }
    }
    QJsonArray chosen;
    for (const auto& [b,item] : opt) if (b->isChecked()) chosen.append(item);
    sending = true;
    status();
    submit({{"action","saveGroups"},{"groups",draft},{"expand",chosen}},[this](QString code,QJsonObject){
        sending = false;
        status();
        if (code=="ACCESS_CHANGED") hint->setText(t("groupExpired"));
        if (code=="CONTROL_BUSY") hint->setText(t("groupBusy"));
    });
}
} // namespace CuaMux::Panel
