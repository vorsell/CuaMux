#include "PermissionsView.h"
#include "Design.h"
#include "Models/Indicators.h"
#include <QTextDocument>
#include <QCheckBox>
#include <QComboBox>
#include <QDateTime>
#include <QSignalBlocker>
#include <QSpinBox>
#include "GrantTable.h"
#include <QAccessible>
#include <QTabBar>
#include <QStyle>

namespace CuaMux::Panel {
namespace {
QString deadline(qint64 until, const Text& t)
{
    if (until<=0) return "—";
    return until>253402300799999LL ? t("forever") : QDateTime::fromMSecsSinceEpoch(until).toString("MM-dd HH:mm:ss");
}

QJsonObject selected(QTableWidget* table)
{
    const auto items = table->selectedItems();
    if (items.isEmpty()) return {};
    const int r = items.first()->row();
    for (auto item : items) if (r!=item->row()) return {};
    return table->item(r,0)->data(Qt::UserRole).toJsonObject();
}

QString capability(const QString& key,const Text& t)
{
    const auto verb=key.section('.',0,0);
    if (key.contains('.') && (verb=="read" || verb=="apply" || verb=="save"))
        return t("cap."+verb)+" · "+t("opt."+key.section('.',1));
    return t(key=="Assist"?"preset.assist":key);
}

QString duration(qint64 end, const Text& t)
{
    return end>253402300799999LL?t("forever"):remaining(end);
}

QString quota(const QJsonObject& row, const Text& t)
{
    QStringList scopes;
    for (auto value:row["abilities"].toArray())
        scopes << t("ability."+value.toString().toLower());
    const int limit=row["operations"].toInt();
    auto term=QString::number(row["duration"].toInt())+" "+t("seconds");
    if (limit<=0) return term;
    auto count=QString::number(limit);
    if(row["state"]=="Active") count=QString::number(row["remaining"].toInt())+"/"+count;
    return scopes.join(", ")+" × "+count+" · "+term;
}

QStringList actorDetails(const QJsonObject& actor,const QJsonObject& document,const Text& t,QString& detail)
{
    QStringList rights,scopes,times,lines;
    const auto items=actor["items"].toArray();
    auto add=[](QStringList& list,const QString& value) { if(!list.contains(value)) list << value; };
    if (items.isEmpty()) {
        for (const auto& name:strings(actor["rights"].toArray())) add(rights,capability(name,t));
        if(actor["reviewer"].toBool()) add(rights,t("Review"));
        if(!rights.isEmpty()) {
            scopes<<actor["session"].toString(t("global"));
            times<<duration(actor["until"].toInteger(),t);
        }
    } else {
        QHash<QString,QString> labels;
        for (auto cell:document["groups"].toArray()) {
            const auto group=cell.toObject();
            labels[group["id"].toString()]=groupName(group,t);
        }
        for(auto cell:items) {
            const auto item=cell.toObject();
            auto key=item["key"].toString(), group=item["group"].toString();
            auto scope=item["session"].toString(t("global"));
            auto end=item["until"].toInteger();
            add(rights,labels.value(group,group));
            add(scopes,scope);
            add(times,duration(end,t));
            lines<<capability(key,t)+" · "+scope+" · "+deadline(end,t);
        }
        if(actor["reviewer"].toBool()) add(rights,t("Review"));
    }
    detail=lines.join('\n');
    auto join=[](const QStringList& list){return list.isEmpty()?QString("—"):list.join(" · ");};
    return {join(rights),join(scopes),join(times)};
}

// The request ID is the action key. Only the actor ID belongs in the client ID column.
void populate(QTableWidget* table, const QJsonArray& rows, const Text& t, bool requests,
              const QString& focus, const QJsonObject& document)
{
    const auto previous=selected(table)["id"].toString();
    const QSignalBlocker guard(table);
    table->clearSelection();
    table->setRowCount(int(rows.size()));
    table->setAccessibleName(t(table->objectName()));
    table->setHorizontalHeaderLabels(requests?
        QStringList{t("owner"),t("kind"),t("target"),t("quota"),t("mode"),t("status"),t("left"),t("clientId")}:
        QStringList{t("owner"),t("Rights"),t("scope"),t("left"),t("clientId")});
    int picked=-1;
    for (int r=0; r<rows.size(); ++r) {
        const auto row=rows[r].toObject();
        const auto id=row["id"].toString();
        const auto actor=requests?row["actor"].toString():id;
        const auto name=row[requests?"owner":"name"].toString();
        QStringList values{name+" · "+actor.left(8)};
        QString detail;
        if(requests) {
            const auto mode=row["mode"].toString();
            values<<t(row["kind"].toString())<<(row["target"]=="*"?t("global"):row["target"].toString())
                  <<quota(row,t)<<t(mode=="Reviewer"?"reviewerMode":mode)<<t(row["state"].toString())
                  <<duration(row["until"].toInteger(),t);
        } else values<<actorDetails(row,document,t,detail);
        values<<actor;
        for (int c=0;c<values.size();++c) {
            auto v=cell(values[c]);
            const auto more=!requests && c>=1 && c<=3 && !detail.isEmpty()?detail:values[c];
            v->setToolTip(Qt::convertFromPlainText(c==0?name+" · "+actor:more));
            if (!c) v->setData(Qt::UserRole,row);
            if(requests && c==5) {
                const auto mark=row["state"]=="Active"?Design::Status::Active:Design::Status::Waiting;
                v->setData(Design::statusRole,static_cast<int>(mark));
            }
            table->setItem(r,c,v);
        }
        if (!id.isEmpty() && id==(focus.isEmpty()?previous:focus)) picked=r;
    }
    if (picked>=0) table->setCurrentCell(picked,0,QItemSelectionModel::ClearAndSelect|QItemSelectionModel::Rows);
    else table->setCurrentCell(-1,-1);
}

void tick(QTableWidget* table, bool requests, const Text& t)
{
    for(int r=0;r<table->rowCount();++r) {
        const auto row=table->item(r,0)->data(Qt::UserRole).toJsonObject();
        QStringList times;
        if (!requests) for(auto v:row["items"].toArray()) {
            const auto time=duration(v.toObject()["until"].toInteger(),t);
            if (!times.contains(time)) times<<time;
        }
        const auto end=row["until"].toInteger();
        if (times.isEmpty() && end>0) times<<duration(end,t);
        if (times.isEmpty()) continue;
        auto item=table->item(r,requests?6:3);
        const auto value=times.join(" · ");
        if (item->text()!=value) {
            item->setText(value);
            if(requests || row["items"].toArray().isEmpty()) item->setToolTip(deadline(end,t));
        }
    }
}

}

PermissionsView::PermissionsView(Text translate, Submit send) : t(std::move(translate)),submit(std::move(send))
{
    auto layout=new QVBoxLayout(this);
    layout->setContentsMargins(0,0,0,0);
    layout->setSpacing(Design::gutter);
    auto block = [&](const QString& id,QLabel*& title,const QStringList& keys) {
        const bool requests=id=="RequestList";
        auto card=Design::sheet(layout,1);
        auto bar=new QHBoxLayout;
        bar->addWidget(title=plain({}),1);
        Design::role(title,"section");
        for (const auto& key : keys) {
            auto control=addButton(bar,key,{},this,[this,key]{invoke(key);});
            if(key=="approve" || key=="grant") Design::role(control,"primary");
            actions<<control;
        }
        card->addLayout(bar);
        auto table=named(new QTableWidget(0,requests?8:5),id);
        tableStyle(table);
        if(requests) Design::statusColumn(table,5);
        table->setWordWrap(false);
        table->setSelectionBehavior(QTableWidget::SelectRows);
        table->setTabKeyNavigation(false);
        table->verticalHeader()->setDefaultSectionSize(40);
        const QList<int> widths=requests?QList<int>{146,104,105,148,106,84,93,108}:QList<int>{193,234,142,110,150};
        for(int c=0;c<widths.size();++c) table->setColumnWidth(c,widths[c]);
        connect(table,&QTableWidget::itemSelectionChanged,this,[this]{ updateActions(); });
        card->addWidget(table,1);
        return table;
    };
    tickets=block("RequestList",summary,{"approve","deny","revoke"});
    actors=block("ActorList",message,{"grant","unassign","stopAssist"});
    named(message,"GrantStatus");
    connect(actors,&QTableWidget::itemSelectionChanged,this,[this]{ showAccessNotice({}); });
}

void PermissionsView::showAccessNotice(const QString& key)
{
    const bool changed=notice!=key;
    if (notice.isEmpty()!=key.isEmpty()) {
        // Restyle only on a transition between a plain heading and a notice.
        message->setProperty("notice",!key.isEmpty());
        message->style()->unpolish(message);
        message->style()->polish(message);
        message->setIndent(key.isEmpty()?0:10);
        message->updateGeometry();
    }
    notice=key;
    auto title=t(actors->rowCount()?"actors":"emptyActors");
    if (!key.isEmpty()) title+=" · "+t(key);
    message->setText(title);
    if (changed && !key.isEmpty() && isVisible() && isActiveWindow() && QAccessible::isActive()) {
        QAccessibleAnnouncementEvent event(message,t(key));
        QAccessible::updateAccessibility(&event);
    }
}

void PermissionsView::updateState(const QJsonObject& state, bool translated)
{
    const auto next=state["view"].toObject();
    const auto previousDoc=document;
    if (state["groups"].isObject()) document=state["groups"].toObject()["document"].toObject();
    const auto rev=state["revision"].toInteger();
    const auto focus=rev!=focusedRevision ? state["request"].toString() : QString();
    if (translated || !focus.isEmpty() || next["tickets"]!=snapshot["tickets"])
        populate(tickets,next["tickets"].toArray(),t,true,focus,document);
    else tick(tickets,true,t);
    focusedRevision=rev;
    if (translated || previousDoc!=document || next["actors"]!=snapshot["actors"]) {
        const auto previous=selected(actors);
        populate(actors,next["actors"].toArray(),t,false,{},document);
        const auto current=selected(actors);
        // Announce only a confirmed loss of access for the selected identity.
        // A clock tick, reorder, removed row or late reply is not a revocation.
        if (previous["id"]!=current["id"]) showAccessNotice({});
        else if (previous["version"]!=current["version"]) {
            const auto until=previous["until"].toInteger();
            if (until>0 && current["until"].toInteger()==0 && current["rights"].toArray().isEmpty()
                && current["items"].toArray().isEmpty() && !current["reviewer"].toBool())
                showAccessNotice(until<=QDateTime::currentMSecsSinceEpoch()?"grantExpired":"grantEnded");
            else showAccessNotice({});
        }
    } else tick(actors,false,t);
    snapshot=next;
    summary->setText(tickets->rowCount()?t("requests")+"   "+QString::number(tickets->rowCount()):t("emptyRequests"));
    showAccessNotice(notice);
    updateActions();
}

void PermissionsView::updateActions()
{
    const auto request=selected(tickets), actor=selected(actors);
    const auto runtime=snapshot["runtime"].toObject();
    const auto items=actor["items"].toArray();
    const bool adjust=!items.isEmpty(), can=!runtime["stopped"].toBool() && !runtime["locked"].toBool();
    const bool pending=can && request["state"]=="Pending";
    bool assist=false;
    for (auto v : items) if (v.toObject()["key"]=="Assist") assist=true;
    for (auto b : actions) {
        const auto action=b->objectName();
        b->setText(t(adjust && action=="grant"?"adjustGrant":action));
        bool allowed=false;
        if (action=="approve") allowed=pending && runtime["audit"].toBool();
        if (action=="deny") allowed=pending;
        if (action=="revoke") allowed=request["state"]=="Active" || request["state"]=="Activating";
        if (action=="grant") allowed=can && runtime["audit"].toBool() && !document.isEmpty() &&
            !actor.isEmpty() && (adjust || actor["rights"].toArray().isEmpty());
        if (action=="unassign") allowed=adjust || !actor["rights"].toArray().isEmpty() || actor["reviewer"].toBool();
        if (action=="stopAssist") { b->setVisible(assist); allowed=can && assist; }
        b->setEnabled(!busy && allowed);
    }
}

void PermissionsView::invoke(const QString& action)
{
    const bool ticket=action=="approve" || action=="deny" || action=="revoke";
    auto grid=ticket?tickets:actors;
    const auto row=selected(grid);
    if (row.isEmpty() || busy) return;
    // Snapshot values, never QJsonValueRef proxies into an object changed by a nested event loop.
    const auto version=document.value("revision");
    const auto epoch=snapshot.value("runtime").toObject().value("epoch");
    QJsonObject request{{"action",action},{"id",row["id"]},{"version",row["version"]}};
    if (action=="grant") {
        if (!grant(request,row)) return;
    } else if (action=="approve") {
        if (!approve(request,row)) return;
    } else if (action=="revoke" || action=="unassign") {
        const auto note=action=="revoke"?t("revokeAsk"):t("unassignAsk");
        Review ask(this,t(action),note+"\n"+row[ticket?"owner":"name"].toString()+" · "+row[ticket?"actor":"id"].toString()+
                   (ticket?"\n"+row["target"].toString():QString()));
        if (!ask.acceptChanges(t,t(action))) return;
    }
    // A name, row number or re-used caption never identifies the target of a modal operation.
    const auto now=selected(grid);
    if (now["id"]!=row["id"] || now["version"]!=row["version"] || now["state"]!=row["state"] ||
        (action=="grant" && version!=document["revision"]) || epoch!=snapshot["runtime"].toObject()["epoch"]) {
        message->setText(t("staleEdit"));
        return;
    }
    busy=true;
    updateActions();
    if (action=="grant") showAccessNotice({});
    submit(request,[this,action,row](QString code,QJsonObject) {
        busy=false;
        updateActions();
        const auto current=selected(actors);
        if (action=="grant" && code=="CONTROL_BUSY" && current["id"]==row["id"] && current["version"]==row["version"])
            showAccessNotice("grantConflict");
    });
}

bool PermissionsView::approve(QJsonObject& request, const QJsonObject& row)
{
    Review ask(this,t("approve"),row["owner"].toString()+" · "+row["actor"].toString()+"\n"+
               t(row["kind"].toString())+" · "+row["target"].toString()+"\n"+t("approvalTip")+"\n"+t("trustTip"));
    auto number=[&](const QString& key,int n) {
        auto box=named(new QSpinBox,key);
        box->setAccessibleName(t(key));
        box->setRange(1,n);
        box->setValue(n);
        ask.box->addWidget(plain(t(key)));
        ask.box->addWidget(box);
        return box;
    };
    auto seconds=number("duration",row["duration"].toInt());
    auto count=row["operations"].toInt()>0?number("operations",row["operations"].toInt()):nullptr;
    QList<QCheckBox*> choices;
    for (const auto& a : strings(row["abilities"].toArray())) {
        auto check=named(new QCheckBox(t("ability."+a.toLower())),a);
        check->setChecked(true);
        ask.box->addWidget(check);
        choices << check;
    }
    if (!ask.acceptChanges(t,t("approve"))) return false;
    request["seconds"]=seconds->value();
    if (count) request["operations"]=count->value();
    QJsonArray abilities;
    for (auto c : choices) if (c->isChecked()) abilities.append(c->objectName());
    if (!choices.isEmpty() && abilities.isEmpty()) { message->setText(t("missingRights")); return false; }
    if (!abilities.isEmpty()) request["abilities"]=abilities;
    return true;
}

bool PermissionsView::grant(QJsonObject& request, const QJsonObject& actor)
{
    const auto items=actor["items"].toArray(), groups=document["groups"].toArray(), profiles=document["profiles"].toArray();
    const bool adjust=!items.isEmpty();
    Review ask(this,t(adjust?"adjustGrant":"grant"),actor["name"].toString()+" · "+actor["id"].toString()+"\n"+
               t(adjust?"keepHint":"grantTip")+"\n"+t("trustTip"));
    auto profile=named(new QTabBar,"ProfileChoice");
    profile->setUsesScrollButtons(true);
    profile->setExpanding(false);
    profile->setDrawBase(false);
    profile->setAccessibleName(t("profileChoice"));
    profile->addTab(t("customGroups"));
    for (auto v : profiles) {
        int i=profile->addTab(groupName(v.toObject(),t).replace("&","&&"));
        profile->setTabData(i,v.toObject()["id"].toString());
        profile->setTabToolTip(i,v.toObject()["id"].toString());
    }
    ask.box->addWidget(profile);
    auto table=named(new GrantTable(int(groups.size()),5),"GrantTable");
    tableStyle(table);
    table->setItemDelegateForColumn(0,new GrantCheck(table));
    table->setAccessibleName(t("GrantTable"));
    table->setTabKeyNavigation(false);
    table->setAccessibleDescription(t("grantNavigation"));
    table->setHorizontalHeaderLabels({t("select"),t("GroupsTab"),t("scope"),t("grantSeconds"),t("permission")});
    table->setColumnWidth(0,80);
    table->setColumnWidth(1,138);
    table->setColumnWidth(2,175);
    table->setColumnWidth(3,148);
    table->setMinimumSize(740,325);
    ask.box->addWidget(table);
    const QSet<QString> scoped{"Read","Sessions","Review","Gui"};
    for (int r=0; r<groups.size(); ++r) {
        const auto group=groups[r].toObject();
        const auto id=group["id"].toString(), title=groupName(group,t);
        auto members=strings(group["members"].toArray());
        QStringList kept, ranges;
        for (auto item : items) {
            auto v=item.toObject();
            if (v["group"]!=id) continue;
            kept << v["key"].toString();
            ranges << v["session"].toString(t("global"))+" · "+deadline(v["until"].toInteger(),t);
        }
        auto check=cell({});
        check->setFlags(check->flags()|Qt::ItemIsUserCheckable);
        check->setCheckState(kept.isEmpty()?Qt::Unchecked:Qt::Checked);
        check->setData(Qt::AccessibleTextRole,t("select")+" "+title);
        check->setData(Qt::UserRole,!kept.isEmpty());
        table->setItem(r,0,check);
        table->setItem(r,1,cell(title));
        if (!kept.isEmpty()) {
            table->setItem(r,2,cell(ranges.first()));
            table->setItem(r,3,cell(t("unchanged")));
            table->item(r,2)->setToolTip(ranges.join('\n'));
            members=kept;
        } else {
            bool global=false;
            for (const auto& key : members) if (!scoped.contains(key)) global=true;
            auto scope=named(new QComboBox,"Scope."+id);
            scope->setAccessibleName(title+" "+t("scope"));
            scope->addItem(t("global"),"");
            if (!global) for (auto s : snapshot["sessions"].toArray()) {
                const auto b=s.toObject();
                scope->addItem(b["owner"].toString()+" / "+b["context"].toString()+" · "+b["id"].toString().left(8),
                               b["id"].toString());
            }
            centerTableChoice(scope);
            scope->setEnabled(!global);
            const auto reason=global ? t("onlyGlobalScope") : QString();
            scope->setAccessibleDescription(reason);
            scope->setToolTip(reason);
            // A cell widget alone has no value in the Qt accessibility grid.
            // Keep the controls as the only source of the submitted values.
            auto scopeCell=cell({});
            table->setItem(r,2,scopeCell);
            scopeCell->setData(Qt::AccessibleDescriptionRole,reason);
            auto describeScope=[scopeCell,scope,reason] {
                scopeCell->setData(Qt::AccessibleTextRole,scope->currentText()+
                    (reason.isEmpty()?QString():" · "+reason));
            };
            connect(scope,&QComboBox::currentTextChanged,table,describeScope);
            describeScope();
            table->addEditor(r,2,scope);
            auto seconds=named(new QSpinBox,"Seconds."+id);
            seconds->setAlignment(Qt::AlignCenter);
            seconds->setRange(0,2592000);
            seconds->setValue(1800);
            seconds->setAccessibleName(title+" "+t("grantSeconds"));
            auto durationCell=cell({});
            table->setItem(r,3,durationCell);
            auto describeDuration=[durationCell,seconds] {
                durationCell->setData(Qt::AccessibleTextRole,QString::number(seconds->value()));
            };
            connect(seconds,&QSpinBox::valueChanged,table,describeDuration);
            describeDuration();
            table->addEditor(r,3,seconds);
        }
        QStringList names;
        for (const auto& member:members) names<<capability(member,t);
        table->setItem(r,4,cell(names.join(", ")));
        table->item(r,4)->setToolTip(names.join("\n"));
    }
    connect(profile,&QTabBar::currentChanged,table,[=](int i){
        if (i<=0) return;
        const QSignalBlocker guard(table);
        const auto selectedIds=profiles[i-1].toObject()["members"].toArray();
        for (int r=0; r<groups.size(); ++r)
            table->item(r,0)->setCheckState(selectedIds.contains(groups[r].toObject()["id"])?Qt::Checked:Qt::Unchecked);
    });
    connect(table,&QTableWidget::itemChanged,profile,[profile](auto item){
        if (item->column()==0) profile->setCurrentIndex(0);
    });
    if (adjust && actor["profile"].isString()) {
        const QSignalBlocker guard(profile);
        QSet<QString> current;
        for (auto v : items) current.insert(v.toObject()["group"].toString());
        for (int i=1; i<profile->count(); ++i) if (profile->tabData(i).toString()==actor["profile"].toString()) {
            auto members=strings(profiles[i-1].toObject()["members"].toArray());
            if (current==QSet<QString>(members.begin(),members.end())) profile->setCurrentIndex(i);
        }
    }
    auto toggle=named(new QCheckBox, "ToggleSelectedGroup");
    auto hint=new QHBoxLayout;
    hint->addWidget(toggle);
    hint->addSpacing(12);
    hint->addWidget(plain(t("grantNavigation")),1);
    ask.box->addLayout(hint);
    // Shift+Tab from Cancel enters the grid at the selected row rather than
    // walking through every embedded duration and scope editor in reverse.
    QWidget::setTabOrder(toggle,table);
    auto sync=[toggle,table,this]{
        const int r=table->currentRow();
        toggle->setEnabled(r>=0);
        if (r<0) return;
        const QSignalBlocker guard(toggle);
        toggle->setText(t("select")+" · "+table->item(r,1)->text().replace("&","&&"));
        toggle->setChecked(table->item(r,0)->checkState()==Qt::Checked);
    };
    connect(toggle,&QCheckBox::toggled,table,[table](bool on){
        if (auto c=table->item(table->currentRow(),0)) c->setCheckState(on ? Qt::Checked : Qt::Unchecked);
    });
    connect(table,&QTableWidget::currentCellChanged,table,sync);
    connect(table,&QTableWidget::itemChanged,table,sync);
    connect(profile,&QTabBar::currentChanged,table,sync);
    if (table->rowCount()>0) table->setCurrentCell(0,0);
    sync();
    if (!ask.acceptChanges(t,{},table)) return false;
    QJsonArray scopes;
    for (int r=0; r<groups.size(); ++r) {
        auto check=table->item(r,0);
        if (check->checkState()!=Qt::Checked) continue;
        QJsonObject scope{{"id",groups[r].toObject()["id"]}};
        if (check->data(Qt::UserRole).toBool()) scope["keep"]=true;
        else {
            auto session=static_cast<QComboBox*>(table->editorAt(r,2))->currentData().toString();
            auto n=static_cast<QSpinBox*>(table->editorAt(r,3))->value();
            if (!session.isEmpty()) scope["session"]=session;
            if (n) scope["seconds"]=n;
        }
        scopes.append(scope);
    }
    if (scopes.isEmpty()) { message->setText(t("missingRights")); return false; }
    request["groupVersion"]=document["revision"];
    request["selection"]=QJsonObject{{"profile",profile->currentIndex()>0 ? QJsonValue(profile->tabData(profile->currentIndex()).toString()) : QJsonValue(QJsonValue::Null)},
                                    {"scopes",scopes},{"adjust",adjust}};
    return true;
}
} // namespace CuaMux::Panel
