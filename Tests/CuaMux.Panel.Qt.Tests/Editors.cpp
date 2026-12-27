#include "Models/SettingsDraft.h"
#include "Views/SettingsView.h"
#include "Views/PermissionsView.h"
#include <QApplication>
#include <QAccessible>
#include <QCheckBox>
#include <QComboBox>
#include <QFile>
#include <QElapsedTimer>
#include <QDateTime>
#include <QPersistentModelIndex>
#include <QJsonDocument>
#include <QKeyEvent>
#include <QMouseEvent>
#include <QLineEdit>
#include <QTimer>
#include <QScrollBar>
#include <QSpinBox>
#include <iostream>

using namespace CuaMux::Panel;
void testRuntime(const QJsonObject& sample);
namespace {
void require(bool ok, const char* what) { if (!ok) throw std::runtime_error(what); }
QString identity(const QString& value) {return value;}
template<class T> T* get(QWidget& w, const QString& name)
{
    auto c=w.findChild<T*>(name);
    if (!c) throw std::runtime_error(("missing element "+name).toStdString());
    return c;
}
void compare(const QJsonObject& sample)
{
    const auto panel=sample["groups"].toObject();
    const auto doc=panel["document"].toObject();
    const auto fields=sample["settings"].toObject()["fields"].toArray();
    const auto groups=doc["groups"].toArray();
    const auto catalog=panel["catalog"].toArray();
    require(fields.size()==92 && groups.size()==10 && catalog.size()==256,"update reference sizes intentionally");
    QSet<QString> expanded;
    for (auto v : fields) expanded.insert(v.toObject()["category"].toString());
    for (const QString& k : QStringList{"profiles","compact","detail","pending","theme"}) {
        const auto baseline=sample[k].toArray();
        auto found=columns(doc,catalog,fields,identity,k=="profiles",k=="theme"?"gui.theme":"",k=="pending",
                           k=="detail"?expanded:QSet<QString>{});
        require(baseline.size()==found.size(),"wrong column count");
        QSet<QString> unionKeys;
        for (int i=0; i<found.size(); ++i) {
            const auto expected=baseline[i].toObject();
            const auto& col=found[i];
            require(col.detail==(!col.category.isEmpty() && (k=="detail" || k=="theme")),"incorrect expansion marker");
            require(col.id==expected["id"] && col.keys==strings(expected["keys"].toArray()),"wrong ID/order");
            for (const auto& leaf : col.keys) {
                require(!unionKeys.contains(leaf),"duplicate leaf");
                unionKeys.insert(leaf);
            }
            for (int r=0; r<groups.size(); ++r) {
                auto keys=strings(groups[r].toObject()["members"].toArray());
                require(col.mark({keys.begin(),keys.end()})==expected["marks"].toArray()[r].toString(),"wrong fraction");
            }
        }
        if (k=="theme") require(unionKeys==QSet<QString>{"read.gui.theme","apply.gui.theme","save.gui.theme"},"filter widened");
        if (k=="compact" || k=="detail") require(unionKeys.size()==256,"missing permission");
    }
    auto next=doc;
    for (const auto& key : unassigned(doc,catalog)) {
        const auto id=recommend(doc,panel["defaults"].toObject(),key);
        if (!id.isEmpty()) moveKeys(next,{key},id);
    }
    require(next==sample["batch"].toObject(),"C# batch differs");
    auto delta=groupDelta(doc,next,panel,identity);
    require(delta.size()==unassigned(doc,catalog).size() &&
            delta.filter("read.idleSeconds").size()==1 && delta.filter("read.gui.theme").isEmpty(),"document preview widened");
    next["initialProfile"]="viewer";
    removeRow(next,"viewer",true);
    require(next["initialProfile"]=="","deleted profile must disable automatic assignment");
    removeRow(next,"observe",false);
    require(next["disabled"].toArray().contains("Read"),"removed group not disabled");
    auto more=fields;
    auto artificial=fields.first().toObject();
    artificial["key"]="probe.example";
    more.append(artificial);
    auto extended=catalog;
    extended.append("read.probe.example");
    auto view=columns(doc,extended,more,identity,false,"probe.example",true,{});
    require(view.size()==1 && view.first().id=="read.probe.example","new permission inherited other verbs");
    std::cout << "PASS C# comparison: 92 settings, 10 groups, 26 summary columns, 256 leaves, all marks, pending, profiles, theme filter, batch and one extra field\n";
}

void settingsCases(QJsonObject settings)
{
    SettingsDraft d;
    require(d.read(settings) && !d.read(settings),"duplicate version");
    d.edit("idleSeconds","0061");
    d.edit("gui.startup","tray");
    d.edit("logsDirectory","TestLogs");
    require(d.changes("general",false).size()==1 && d.changes("general",true).size()==2 &&
            d.value("idleSeconds")=="61","apply must skip restart");
    auto push=[&](const QString& side,const QString& value){
        auto fields=settings["fields"].toArray();
        for (int i=0; i<fields.size(); ++i) {
            auto f=fields[i].toObject();
            if (f["key"]=="idleSeconds") { f[side]=value; fields[i]=f; }
        }
        settings["fields"]=fields;
        settings["version"]=d.version+1;
        d.read(settings);
    };
    push("current","61");
    require(!d.conflict("idleSeconds") && d.changes("general",false).isEmpty(),"live push lost saved draft");
    push("saved","62");
    require(d.conflict("idleSeconds") && d.value("idleSeconds")=="61" &&
            d.issue("general",true)=="idleSeconds","missed conflict");
    d.edit("idleSeconds","0");
    require(!d.issue("general",false).isEmpty(),"invalid number");
    d.edit("idleSeconds","62");
    push("current","62");
    require(d.count("general")==1,"committed value still pending");
    d.clear("general");
    require(!d.count("general") && d.count("storage")==1,"cleared unrelated tab");
    d.resetGroup("services");
    require(d.value("idleSeconds")=="60","reset");
    std::cout << "PASS independent drafts, persistence vs runtime, restart-only, invalid input, reset, external changes\n";
}

// Bound the cost of repeated updates independently of machine speed. A wide
// table can keep item data, but must not create a widget per cell or rebuild
// the current selection just because another state frame has arrived.
void checkWideGrid(SettingsView& options, QTableWidget* table, const QJsonObject& state)
{
    auto toggle=get<QPushButton>(options,"expandSettings");
    auto bar=table->horizontalScrollBar();
    const auto left=table->verticalHeader()->geometry().left();
    QElapsedTimer timer;
    timer.start();
    toggle->click();
    QApplication::processEvents();
    const auto build=timer.elapsed();
    require(table->columnCount()==256 && bar->maximum()>0,"wide matrix unavailable");
    for (int r=0; r<table->rowCount(); ++r)
        for (int c=0; c<table->columnCount(); ++c)
            require(!table->cellWidget(r,c),"one widget per permission");
    table->setCurrentCell(0,table->columnCount()-1);
    QPersistentModelIndex selection(table->currentIndex());
    auto ax=QAccessible::queryAccessibleInterface(table);
    auto view=ax?ax->tableInterface():nullptr;
    require(view && view->columnCount()==256 && view->cellAt(0,0),"off-screen permission unavailable");
    timer.restart();
    for (int i=0; i<120; ++i) {
        options.updateState(state,false);
        bar->setValue(int(qint64(bar->maximum())*i/119));
        QApplication::processEvents();
    }
    require(selection.isValid() && selection==table->currentIndex() && bar->value()==bar->maximum() &&
            table->verticalHeader()->geometry().left()==left,"idle updates reset the matrix");
    std::cout << "PASS wide matrix: 256 columns, stable selection and header, no cell widgets, rebuild="
              << build << "ms, 120 hidden scroll/update steps=" << timer.elapsed() << "ms\n";
    toggle->click();
    table->setCurrentCell(0,0);
    QApplication::processEvents();
    require(table->columnCount()==26,"failed to collapse matrix");
}

void viewCases(const QJsonObject& sample)
{
    struct Silent final : QObject {
        bool eventFilter(QObject* obj, QEvent* e) override {
            if (e->type()==QEvent::Polish) if (auto dialog=qobject_cast<QDialog*>(obj))
                dialog->setAttribute(Qt::WA_DontShowOnScreen);
            return false;
        }
    } silent;
    qApp->installEventFilter(&silent);
    testRuntime(sample);
    QJsonObject state{{"settings",sample["settings"]},{"groups",sample["groups"]}};
    QList<QJsonObject> sent;
    Submit send=[&](QJsonObject body,Done done){
        sent<<body;
        if (done) done("OK",{});
    };
    SettingsView options(identity,send);
    options.updateState(state,true);
    auto nav=get<QTabBar>(options,"SettingTabs");
    require(nav->count()==7,"missing tab");
    get<QLineEdit>(options,"Setting.idleSeconds")->setText("65");
    for (int i=0; i<nav->count(); ++i) {
        nav->setCurrentIndex(i);
        QApplication::sendPostedEvents(nullptr,QEvent::DeferredDelete);
        for (auto v : sample["settings"].toObject()["fields"].toArray()) {
            auto f=v.toObject();
            if (nav->tabText(i).startsWith("tab."+f["tab"].toString()))
                require(!get<QWidget>(options,"Setting."+f["key"].toString())->accessibleName().isEmpty(),"setting has no name");
        }
    }
    get<QPushButton>(options,"GroupsTab")->click();
    auto table=get<QTableWidget>(options,"GroupTable");
    require(table->rowCount()==12 && table->columnCount()==26 && !table->verticalHeader()->isHidden(),"frozen row names");
    options.setAttribute(Qt::WA_DontShowOnScreen);
    options.resize(1050,630);
    options.show();
    QApplication::processEvents();
    checkWideGrid(options,table,state);
    table->setFocus();
    table->setCurrentCell(0,0);
    const auto rowOrigin=table->verticalHeader()->geometry();
    QKeyEvent right(QEvent::KeyPress,Qt::Key_Right,Qt::NoModifier);
    for (int i=0; i<25; ++i) QApplication::sendEvent(table,&right);
    require(table->currentColumn()==25 && table->horizontalScrollBar()->value()>0 &&
            table->verticalHeader()->geometry()==rowOrigin,"horizontal navigation moved row header");
    QKeyEvent expand(QEvent::KeyPress,Qt::Key_Return,Qt::ControlModifier);
    QApplication::sendEvent(table,&expand);
    require(table->columnCount()>26 && table->columnCount()<256,"keyboard should expand one category only");
    table->setCurrentCell(0,0);
    get<QLineEdit>(options,"GroupSearch")->setText("gui.theme");
    require(table->columnCount()==3,"filtered matrix size");
    auto ax=QAccessible::queryAccessibleInterface(table);
    require(ax && ax->tableInterface() && ax->tableInterface()->columnCount()==3,"matrix accessibility");
    const auto original=table->item(0,0)->text();
    QKeyEvent key(QEvent::KeyPress,Qt::Key_Space,Qt::NoModifier);
    QApplication::sendEvent(table,&key);
    require(nav->tabText(nav->currentIndex()).contains("(1)"),"missing draft marker");
    require(original!="✓" && table->item(0,0)->text()=="✓" && sent.isEmpty(),"draft was not local");
    nav->setCurrentIndex(0);
    QApplication::sendPostedEvents(nullptr,QEvent::DeferredDelete);
    require(get<QLineEdit>(options,"Setting.idleSeconds")->text()=="65","navigation lost draft");
    QJsonObject a{{"name","same"},{"id","a"},{"version",1},{"rights",QJsonArray{"Read"}}};
    auto b=a; b["id"]="b";
    QJsonObject view{{"runtime",QJsonObject{{"audit",true},{"epoch",1}}},{"actors",QJsonArray{a,b}}};
    state["view"]=view;
    PermissionsView perms(identity,send);
    perms.setAttribute(Qt::WA_DontShowOnScreen);
    perms.updateState(state,true);
    auto list=get<QTableWidget>(perms,"ActorList");
    list->selectRow(1);
    view["actors"]=QJsonArray{b,a};state["view"]=view;perms.updateState(state,false);
    require(list->selectedItems().first()->row()==0,"duplicate names switched target");
    auto remove=get<QPushButton>(perms,"unassign");
    auto accept=[] { static_cast<QDialog*>(QApplication::activeModalWidget())->accept(); };
    QTimer::singleShot(0,&perms,[&] {
        b["version"]=2;
        view["actors"]=QJsonArray{b,a};state["view"]=view;perms.updateState(state,false);
        accept();
    });
    remove->click();
    require(sent.isEmpty(),"revoked version accepted");
    QTimer::singleShot(0,&perms,[&] {
        view["runtime"]=QJsonObject{{"epoch",9}};
        state["view"]=view;perms.updateState(state,false);
        accept();
    });
    remove->click();
    require(sent.isEmpty(),"old permission confirmation survived epoch change");
    QTimer::singleShot(0,&perms,accept);
    remove->click();
    require(sent.size()==1 && sent.first()["id"]=="b" && sent.first()["version"].toInt()==2,"wrong actor");
    view["actors"]=QJsonArray{a};state["view"]=view;perms.updateState(state,false);
    require(!remove->isEnabled(),"vanished actor reused");
    // Drive only the in-memory mock. Never select or approve a real caller.
    a["rights"]=QJsonArray{};
    state["view"]=QJsonObject{{"runtime",QJsonObject{{"audit",true},{"epoch",10}}},
                              {"actors",QJsonArray{a}},
                              {"sessions",QJsonArray{QJsonObject{{"id","s1"},{"owner","test"},{"context","notes"}}}}};
    perms.updateState(state,false);
    list->selectRow(0);
    bool centeredCheck=false;
    bool entered=false, navigated=false, exited=false, confirmedReachable=false;
    bool announced=false, values=false, cancelDefault=false, edited=false;
    QTimer::singleShot(60,&perms,[&] {
        auto dialog=QApplication::activeModalWidget();
        if (!dialog) return;
        auto grid=dialog->findChild<QTableWidget*>("GrantTable");
        auto cancel=dialog->findChild<QPushButton*>("CancelAction");
        if (grid && cancel) {
            QEvent style(QEvent::StyleChange);
            QApplication::sendEvent(dialog,&style);
            if (auto buttons=dialog->findChild<QDialogButtonBox*>())
                QApplication::sendEvent(buttons,&style);
            cancelDefault=cancel->isDefault() && dialog->focusWidget()==cancel;
            QKeyEvent back(QEvent::KeyPress,Qt::Key_Backtab,Qt::ShiftModifier);
            QApplication::sendEvent(cancel,&back);
            entered=dialog->focusWidget()==grid && grid->currentRow()==0;
            navigated=entered;
            QKeyEvent nextColumn(QEvent::KeyPress,Qt::Key_Right,Qt::NoModifier);
            for (int c=1;c<4;++c) {
                QApplication::sendEvent(dialog->focusWidget(),&nextColumn);
                if (dialog->focusWidget()!=grid || grid->currentColumn()!=c) {
                    auto focus=dialog->focusWidget();
                    std::cerr<<"Expected GrantTable c="<<c<<", actual "<<grid->currentColumn()
                             <<" focus="<<(focus?focus->objectName().toStdString():"none")<<'\n';
                }
                navigated=navigated && dialog->focusWidget()==grid && grid->currentColumn()==c;
            }
            auto combo=grid->findChild<QComboBox*>("Scope.observe");
            auto seconds=grid->findChild<QSpinBox*>("Seconds.observe");
            if (navigated && combo && seconds && seconds->alignment().testFlag(Qt::AlignHCenter)) {
                QKeyEvent edit(QEvent::KeyPress,Qt::Key_F2,Qt::NoModifier);
                QKeyEvent done(QEvent::KeyPress,Qt::Key_Return,Qt::NoModifier);
                QKeyEvent up(QEvent::KeyPress,Qt::Key_Up,Qt::NoModifier);
                QKeyEvent down(QEvent::KeyPress,Qt::Key_Down,Qt::NoModifier);
                QKeyEvent left(QEvent::KeyPress,Qt::Key_Left,Qt::NoModifier);
                auto press=[&](QKeyEvent& key) { QApplication::sendEvent(dialog->focusWidget(),&key); };
                edited=combo->currentIndex()==0 && seconds->value()==1800;
                press(edit);
                edited=edited && dialog->focusWidget()==seconds;
                press(up); press(done);
                edited=edited && seconds->value()==1801 && dialog->focusWidget()==grid;
                press(left); press(edit);
                edited=edited && dialog->focusWidget()==combo;
                press(down); press(done);
                edited=edited && combo->currentIndex()==1 && dialog->focusWidget()==grid;
                grid->setCurrentCell(3,2);
                press(edit);
                auto locked=grid->findChild<QComboBox*>("Scope.runtime");
                edited=edited && dialog->focusWidget()==grid && locked && !locked->isEnabled();
                grid->setCurrentCell(0,2);
                combo->setCurrentIndex(0);
                seconds->setValue(1800);
            }
            QKeyEvent tab(QEvent::KeyPress,Qt::Key_Tab,Qt::NoModifier);
            QApplication::sendEvent(dialog->focusWidget(),&tab);
            exited=dialog->focusWidget()==cancel;
            QApplication::sendEvent(cancel,&tab);
            confirmedReachable=dialog->focusWidget()==dialog->findChild<QPushButton*>("ConfirmAction");
            auto p=QAccessible::queryAccessibleInterface(grid);
            auto reader=p?p->tableInterface():nullptr;
            auto name=[reader](int r,int c) {
                auto item=reader?reader->cellAt(r,c):nullptr;
                return item?item->text(QAccessible::Name):QString();
            };
            announced=name(0,2)=="global" && name(3,2).contains("onlyGlobalScope") && name(0,3)=="1800";
            if (combo && seconds) {
                combo->setCurrentIndex(1);
                seconds->setValue(21);
                values=name(0,2).contains("notes") && name(0,3)=="21";
                auto check=grid->item(0,0);
                const auto original=check->checkState();
                auto point=grid->visualItemRect(check).center();
                auto click=[&](QPoint pos){
                    for(auto type:{QEvent::MouseButtonPress,QEvent::MouseButtonRelease}) {
                        QMouseEvent event(type,pos,grid->viewport()->mapToGlobal(pos),Qt::LeftButton,
                            type==QEvent::MouseButtonPress?Qt::LeftButton:Qt::NoButton,Qt::NoModifier);
                        QApplication::sendEvent(grid->viewport(),&event);
                    }
                };
                click(point);
                centeredCheck=check->checkState()!=original;
                click(point);
                centeredCheck=centeredCheck && check->checkState()==original;
            }
        }
        static_cast<QDialog*>(dialog)->reject();
    });
    get<QPushButton>(perms,"grant")->click();
    require(cancelDefault,"grant dialog did not default to Cancel");
    require(centeredCheck,"grant checkbox centre click did not toggle and restore the checkbox");
    require(entered,"Shift+Tab did not enter grant table");
    require(navigated,"Right arrow lost grid focus at a scope or duration editor");
    require(edited,"F2/edit/Enter or non-editable global scope broken");
    require(exited,"Tab did not return to Cancel");
    require(confirmedReachable,"Confirm not keyboard reachable");
    require(announced && values,"missing or stale accessible scope, reason or duration");
    require(sent.size()==1,"cancelled grant submitted a request");
    std::cout<<"PASS grant keyboard entry, navigation, F2/Enter, exit, current values and global-only scope reason\n";
    auto status=get<QLabel>(perms,"GrantStatus");
    auto refresh=[&](QJsonArray rows) {
        auto frame=state["view"].toObject();
        frame["actors"]=rows;
        state["view"]=frame;
        perms.updateState(state,false);
    };
    // No local timer should claim an expiry until a new Manager projection
    // actually removes the last grant from the selected actor.
    a["version"]=3; a["rights"]=QJsonArray{"Read","Gui"}; a["until"]=100;
    refresh({a,b});
    require(status->text()=="actors","clock alone signalled expiry");
    a["version"]=4; a["rights"]=QJsonArray{"Gui"};
    refresh({a,b});
    require(status->text()=="actors","partial loss signalled full expiry");
    a["version"]=5; a["rights"]=QJsonArray{}; a["until"]=0;
    refresh({a,b}); refresh({b,a});
    require(status->text().contains("grantExpired") && status->property("notice").toBool(),
            "expired notice missing after reorder");
    list->selectRow(0);
    require(status->text()=="actors" && !status->property("notice").toBool(),"notice followed another actor");
    b["version"]=10; b["until"]=QDateTime::currentMSecsSinceEpoch()+60000;
    refresh({b,a});
    b["version"]=11; b["rights"]=QJsonArray{}; b["until"]=0;
    refresh({b,a});
    require(status->text().contains("grantEnded"),"early withdrawal mislabeled as expiry");
    refresh({a});
    require(status->text()=="actors","removed actor retained notice");
    std::cout<<"PASS access feedback from changed Manager projections, no false expiry on clock, partial changes or removal\n";
    std::cout<<"PASS all editors, accessible matrix, frozen rows across horizontal scroll, single-category expansion, keyboard local draft, stable identity, concurrent revoke and removal\n";
}
}

void testEditors(const QString& file)
{
    QFile input(file);
    require(input.open(QFile::ReadOnly),"fixture unavailable");
    const auto sample=QJsonDocument::fromJson(input.readAll()).object();
    compare(sample);
    settingsCases(sample["settings"].toObject());
    viewCases(sample);
}
