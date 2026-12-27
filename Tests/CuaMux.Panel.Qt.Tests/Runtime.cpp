#include "App/PanelWindow.h"
#include <QMenu>
#include <QScopeGuard>
#include <QScrollBar>
#include "Models/Languages.h"
#include "Views/RuntimeView.h"
#include "Views/Design.h"
#include "Views/SessionsView.h"
#include "Views/SettingsView.h"
#include <QApplication>
#include <QFile>
#include <QDir>
#include <QDateTime>
#include <QComboBox>
#include <QKeyEvent>
#include <QLineEdit>
#include <QTemporaryDir>
#include <QTimer>
#include <iostream>
#include <stdexcept>

using namespace CuaMux::Panel;
namespace {
void check(bool ok,const char* reason) { if (!ok) throw std::runtime_error(reason); }
QString id(const QString& s) { return s; }
template<class T=QPushButton> T* find(QWidget& w,const QString& name)
{
    auto control=w.findChild<T*>(name);
    if (!control) throw std::runtime_error(("missing "+name).toStdString());
    return control;
}
class MockTray final : public Tray {
public:
    QStringList bodies;
    bool online=false;
    void remove() override { notify(0,{}); online=false; }
    bool ready() const override { return online; }
    void update(const TrayVisual&) override { online=true; }
    bool banner(const QString& text) override { bodies<<text; return true; }
    void click() {follow();}
};

struct NoTransport final : Link {
    QByteArray read(bool,int,bool) override { return {}; }
    void write(const QByteArray&) override {}
    void cancel() noexcept override {}
};

void windowFrames()
{
    auto link=std::make_unique<NoTransport>();
    link->scope={"offline","generation"};
    Connection connection(std::move(link));
    auto tray=std::make_unique<MockTray>();
    auto surface=tray.get();
    PanelWindow window(connection,std::move(tray));
    auto stop=qScopeGuard([&]{ connection.stop(); });
    window.setAttribute(Qt::WA_DontShowOnScreen);
    QJsonObject state{{"revision",2},{"mode","off"},{"theme","light"},{"language","zh"},{"page","sessions"},
        {"notice",QJsonObject{{"serial",9},{"count",1}}},{"view",QJsonObject{{"runtime",QJsonObject{{"epoch",4},{"audit",true}}}}}};
    window.apply(state);
    check(!window.isVisible() && surface->ready() && surface->menu && surface->bodies.size()==1,"temporary tray startup");
    state.remove("notice");
    window.apply(state);
    check(!window.isVisible() && !surface->ready() && surface->bodies.last().isEmpty(),"tray not withdrawn");
    state["mode"]="window";state["revision"]=3;state["page"]="runtime";
    state["theme"]="dark";state["language"]="en";
    window.apply(state);
    check(window.isVisible() && find(window,"Nav.runtime")->isChecked(),"restore to runtime");
    find(window,"Nav.sessions")->click();
    window.apply(state);
    check(find(window,"Nav.sessions")->isChecked(),"refresh undid navigation");
    state["revision"]=2;state["mode"]="tray";window.apply(state);
    check(window.isVisible(),"old visibility replayed");
    window.hide();
    std::cout<<"PASS full window construction, temporary tray only, withdrawal, language switch and revision-safe navigation\n";
}

void indicators()
{
    QJsonObject r{{"audit",true},{"broker",true},{"locked",true}};
    const QJsonObject ticket{{"state","Pending"},{"mode","Dialog"}};
    QJsonObject view{{"tickets",QJsonArray{ticket,QJsonObject{{"state","Pending"},{"mode","TwoStep"}}}}};
    auto visual=[&] {view["runtime"]=r;return trayVisual(view,id);};
    check(visual().icon=="StandbyPending" && visual().pending==1,"pending count");
    r["elevatedExecutor"]=true;
    check(visual().icon=="IdlePending","elevated idle");
    r["active"]=1;
    check(visual().icon=="ActivePending","work without a binding");
    r["paused"]=true;
    r["checkTarget"]=true;
    check(visual().icon=="PausedWarning","warning priority");
    r["stopped"]=true;
    const auto v=visual();
    check(v.icon=="StoppedWarning" && v.tip.contains("broker") && v.tip.contains("pendingTip") &&
          v.tip.contains("locked"),"stop priority and tooltip");
    view["tickets"]=QJsonArray{};
    r["checkTarget"]=false;
    check(visual().icon=="StoppedBroker","broker badge");
    r["broker"]=false;
    check(visual().icon=="Stopped","no badge");
    r["stopHotkey"]="Ctrl+F10";
    r["hotkeyEnabled"]=true;
    check(hotkeyText(r,id)=="keyUnavailable\nCtrl + F10","hotkey coverage");
    MockTray tray;
    QList<qint64> ids;
    tray.clicked=[&](qint64 serial){ids<<serial;};
    check(!tray.notify(41,"a"),"receipt without delivery");
    tray.update(v);
    check(tray.notify(41,"a")==41 && !tray.notify(41,"a") && tray.bodies.size()==1,"duplicate banner");
    tray.notify(0,{});
    tray.click();
    check(ids.isEmpty() && tray.bodies.last().isEmpty(),"withdrawn click");
    tray.notify(42,"b");
    tray.click();tray.click();
    tray.remove();
    tray.click();
    check(ids==QList<qint64>{42} && tray.bodies.last().isEmpty(),"notification delivered twice");
    std::cout<<"PASS tray priority, secondary indicators, pending count, silent banner lifecycle and one-shot navigation\n";
}

void settings(const QJsonObject& sample)
{
    QTemporaryDir dir;
    check(dir.isValid() && QDir(dir.path()).mkdir("pt-BR"),"language sandbox");
    auto write=[&](const QString& file,const QByteArray& data) {
        QFile f(dir.filePath(file));
        check(f.open(QFile::WriteOnly) && f.write(data)==data.size(),"language sample");
    };
    write("En.json",R"({"languageName":"English","a":"fallback","b":"B"})");
    write("pt-BR/a.json",R"({"languageName":"Portuguese","a":"  "})");
    write("pt-BR/b.json",R"({"b":"local"})");
    write("pt-BR/bad.json","[");
    write("not_a_code.json",R"({"languageName":"ignored"})");
    Languages packs(dir.path());
    check(packs.codes()==QStringList{"en","pt-br"} && packs.name("pt-br")=="Portuguese" &&
          packs.text("PT-BR","a")=="fallback" && packs.text("pt-br","b")=="local" &&
          packs.text("pt-br","other")=="other","language pack fallback");

    SettingsDraft draft;
    auto fields=[](int version,const QString& current,const QString& saved) {
        return QJsonObject{{"version",version},{"fields",QJsonArray{QJsonObject{{"key","gui.theme"},
            {"tab","general"},{"current",current},{"saved",saved}}}}};
    };
    draft.read(fields(1,"system","system"));
    draft.edit("gui.theme","dark");
    draft.preference("gui.theme","light");
    draft.read(fields(2,"light","system"));
    check(!draft.conflict("gui.theme") && draft.value("gui.theme")=="dark","local theme conflict");
    draft.preference("gui.theme","system");
    draft.read(fields(3,"system","light"));
    check(draft.conflict("gui.theme"),"local theme masked disk conflict");

    QList<QJsonObject> sent;
    SettingsView widget(id,[&](QJsonObject q,Done){sent<<q;});
    auto state=sample;
    auto model=state["settings"].toObject();
    model["logs"]=dir.path();
    model["screenshots"]="relative";
    state["settings"]=model;
    widget.updateState(state,true);
    check(find(widget,"Browse.desktop.library") && find(widget,"SettingsHelp")->menu(),"settings tools");
    check(widget.locate("logsDirectory"),"storage tab");
    find<QLineEdit>(widget,"Setting.logsDirectory")->setText("another location");
    widget.updateState({},false);
    const auto open=find(widget,"Open.logsDirectory");
    check(open->isEnabled() && open->toolTip()==dir.path() && !find(widget,"Open.screenshotsDirectory")->isEnabled()
        && sent.isEmpty(),"draft or missing page redirected folder action");
    check(widget.locate("emergencyStop.hotkey") && !widget.locate("unknown"),"guided setting");
    auto record=find(widget,"RecordHotkey");
    auto field=find<QLineEdit>(widget,"Setting.emergencyStop.hotkey");
    const auto before=field->text();
    auto key=[record](int k) {
        QKeyEvent event(QEvent::KeyPress,k,Qt::NoModifier);
        QApplication::sendEvent(record,&event);
    };
    record->click(); key(Qt::Key_Escape); key(Qt::Key_F8);
    check(field->text()==before,"cancelled recording");
    record->click();
    QFocusEvent blur(QEvent::FocusOut);
    QApplication::sendEvent(record,&blur);
    key(Qt::Key_F8);
    check(field->text()==before,"blur kept sampling");
    record->click(); key(Qt::Key_F8); key(Qt::Key_F7);
    check(field->text()=="F8" && sent.isEmpty(),"recording affected runtime");
    check(widget.locate("sounds.enabled"),"feedback settings");
    for (const auto& cue:QStringList{"notification","emergencyStop","resume","warning"}) {
        find(widget,"Preview."+cue)->click();
        check(sent.size()==1 && sent.last()["action"]=="previewSound" && sent.last()["id"]==cue,"preview id");
        sent.clear();
    }
    std::cout<<"PASS split languages, fallback, quick preference conflicts, effective directories, guide, focused recording and four preview IDs\n";
}
}

void measureVisible(PanelWindow& window,const QString& file);

void testVisible(const QString& file)
{
    auto link=std::make_unique<NoTransport>();
    link->scope={"offline","generation"};
    Connection connection(std::move(link));
    PanelWindow window(connection,std::make_unique<MockTray>());
    // Drain pending presence callbacks while the receiver is still alive, also on failure.
    auto stop=qScopeGuard([&]{ connection.stop(); });
    measureVisible(window,file);
}

// Inspect synthetic widgets without a desktop or Manager. Only --layout writes images.
void testLayout(const QJsonObject& sample, const QString& folder)
{
    QDir output(folder);
    if(!folder.isEmpty()) check(output.exists() && output.isEmpty(),"use an empty layout report directory");
    auto link=std::make_unique<NoTransport>();
    link->scope={"offline","generation"};
    Connection connection(std::move(link));
    PanelWindow window(connection,std::make_unique<MockTray>());
    auto stop=qScopeGuard([&]{connection.stop();});
    window.setAttribute(Qt::WA_DontShowOnScreen);
    auto button=[&](const QString& key){ return find(window,key); };
    auto capture=[&](const QString& tag) {
        QApplication::processEvents();
        QApplication::processEvents();
        if(!folder.isEmpty()) check(window.grab().save(output.filePath(tag+".png")),"layout image");
    };
    const auto expiry=QDateTime::currentMSecsSinceEpoch()+185000;
    QJsonObject runtime{{"epoch",2},{"executor",true},{"audit",true},{"simulated",true},{"idleSeconds",300},
        {"coverage","inactive"},{"stopHotkey","Ctrl+Alt+Shift+F10"},{"queued",3}};
    QJsonObject session{{"id","one"},{"owner","Workspace"},{"context","main"},{"target","Editor"},
        {"level","mock"},{"probe","—"},{"expires",expiry}};
    auto second=session;
    second["id"]="two";second["context"]="notes";second["target"]="Notes";second["paused"]=true;
    QJsonObject actor{{"name","Workspace"},{"id","actor-48ddce"},{"version",1},
        {"rights",QJsonArray{"Read","Sessions"}},{"until",expiry}};
    QJsonObject ticket{{"owner","Workspace"},{"actor",actor["id"]},{"id","req-f79d"},{"target","Editor"},
        {"kind","Elevation"},{"mode","Dialog"},{"state","Pending"},{"version",2},{"duration",180},
        {"operations",4},{"remaining",0},{"abilities",QJsonArray{"read"}},{"until",expiry}};
    QJsonObject view{{"runtime",runtime},{"sessions",QJsonArray{session,second}},
        {"tickets",QJsonArray{ticket}},{"actors",QJsonArray{actor}}};
    QJsonObject state{{"settings",sample["settings"]},{"groups",sample["groups"]},{"view",view},
        {"mode","window"},{"focus",false},{"page","sessions"}};
    for(bool dark:{false,true}) {
        state["revision"]=dark?2:1;
        state["theme"]=dark?"dark":"light";
        state["language"]=dark?"en":"zh";
        window.resize(dark?960:1152,dark?620:730);
        window.apply(state);
        const QString prefix=dark?"Dark":"Light";
        auto tabs=find<QTabBar>(window,"SettingTabs");
        tabs->setCurrentIndex(0);
        capture(prefix+"Sessions");
        auto hotkey=find<QLabel>(window,"StopHotkey");
        check(hotkey->isVisible() && hotkey->text().contains("Ctrl + Alt + Shift + F10"),"shortcut dropped");
        auto collapse=button("ToggleRail");
        button("Nav.permissions")->click();
        capture(prefix+"Permissions");
        auto grid=find<QTableWidget>(window,"RequestList");
        check(grid->columnCount()==8 && grid->item(0,7)->text()=="actor-48ddce" &&
              grid->item(0,0)->data(Qt::UserRole).toJsonObject()["id"]=="req-f79d" &&
              grid->item(0,3)->text().contains("× 4") && !grid->item(0,6)->text().isEmpty(),"request projection");
        grid->selectRow(0);
        auto metrics=[&]{
            QList<int> heights;
            for(auto key:{"ToggleRail","Nav.sessions","Nav.permissions","Nav.runtime","Nav.settings","ToggleAppearance"})
                heights.append(button(key)->height());
            return heights;
        };
        const auto open=metrics();
        collapse->click();
        capture(prefix+"Rail");
        const auto folded=metrics();
        std::cout<<"RAIL open/folded";
        for(int i=0;i<open.size();++i) std::cout<<" "<<open.at(i)<<"/"<<folded.at(i);
        std::cout<<std::endl;
        check(open==folded,"rail action shrank on collapse");
        check(grid->horizontalHeader()->defaultAlignment()==Qt::AlignCenter &&
              grid->item(0,5)->textAlignment()==Qt::AlignCenter,"unaligned review grid");
        check(button("Nav.permissions")->isChecked() && !button("Nav.permissions")->accessibleName().isEmpty()
            && !grid->selectedItems().isEmpty() && !find<QComboBox>(window,"Language")->isVisible(),"collapsed navigation");
        collapse->click();
        check(find<QComboBox>(window,"Theme")->isVisible(),"lost preferences");
        button("Nav.runtime")->click();
        capture(prefix+"Runtime");
        check(button("RestartPanel")->isVisible() && button("ExitPanel")->isVisible(),"panel controls");
        button("Nav.settings")->click();
        capture(prefix+"Settings");
        check(!button("ExitPanel")->isVisible(),"panel action outside runtime");
        tabs->setCurrentIndex(tabs->count()-1);
        button("GroupsTab")->click();
        capture(prefix+"Groups");
        if(!folder.isEmpty()) {
            auto matrix=find<QTableWidget>(window,"GroupTable");
            int column=0;
            while(column<matrix->columnCount() && !matrix->horizontalHeaderItem(column)->toolTip().contains("read.gui.language")) ++column;
            check(column<matrix->columnCount(),"missing appearance category");
            matrix->setCurrentCell(0,column);
            QKeyEvent expand(QEvent::KeyPress,Qt::Key_Return,Qt::ControlModifier);
            QApplication::sendEvent(matrix,&expand);
            matrix->horizontalScrollBar()->setValue(qMax(0,matrix->horizontalHeader()->sectionPosition(column)-175));
            capture(prefix+"Expanded");
            QApplication::sendEvent(matrix,&expand);
            matrix->horizontalScrollBar()->setValue(0);
        }
        std::cout<<"LAYOUT "<<prefix.toStdString()<<" "<<window.width()<<"x"<<window.height()
                 <<" min="<<window.minimumSizeHint().width()<<"x"<<window.minimumSizeHint().height()<<std::endl;
    }
    const auto tabs=find<QTabBar>(window,"SettingTabs");
    const auto previous=tabs->currentIndex();
    const auto native=QApplication::palette();
    auto contrast=native;
    contrast.setColor(QPalette::Window,Qt::black);
    contrast.setColor(QPalette::Base,Qt::black);
    contrast.setColor(QPalette::Button,Qt::black);
    contrast.setColor(QPalette::Text,Qt::white);
    contrast.setColor(QPalette::WindowText,Qt::white);
    contrast.setColor(QPalette::ButtonText,Qt::yellow);
    contrast.setColor(QPalette::Highlight,QColor("#d8b4fe"));
    contrast.setColor(QPalette::HighlightedText,Qt::black);
    QApplication::setPalette(contrast);
    Design::theme(window,false,true);
    QApplication::processEvents();
    check(window.styleSheet().isEmpty() && !window.property("ink").isValid() &&
          !window.property("accent").isValid() && tabs->currentIndex()==previous &&
          find<QTableWidget>(window,"GroupTable")->isVisible(),"native contrast fallback");
    auto highlighted=[&](QWidget* w,const QRect& rect) {
        const auto image=w->grab(rect).toImage();
        int count=0;
        for(int y=0;y<image.height();++y)
            for(int x=0;x<image.width();++x)
                count+=image.pixelColor(x,y)==contrast.color(QPalette::Highlight);
        return count>image.width()*image.height()/4;
    };
    for (const auto key:{"ProfilesTab","GroupsTab"}) {
        const auto active=button(key);
        active->click();
        auto grid=find<QTableWidget>(window,"GroupTable");
        grid->setFocus();
        grid->setCurrentCell(0,0,QItemSelectionModel::ClearAndSelect);
        capture(QString("Contrast")+key);
        const auto header=grid->verticalHeader();
        const auto first=QRect(0,header->sectionViewportPosition(0),header->width(),header->sectionSize(0));
        check(highlighted(header->viewport(),first),"current group row lacks contrast");
        check(highlighted(grid->viewport(),grid->visualItemRect(grid->item(0,0))),"no selected cell contrast");
        check(active->isChecked() && highlighted(active,active->rect()),"inactive-looking group choice");
        check(highlighted(tabs,tabs->tabRect(previous)) && !highlighted(tabs,tabs->tabRect(previous-1)),
              "selection missing in contrast settings");
    }
    QApplication::setPalette(native);
    Design::theme(window,true,false);
    check(tabs->styleSheet().isEmpty() && button("ProfilesTab")->styleSheet().isEmpty() &&
          button("GroupsTab")->styleSheet().isEmpty() &&
          find<QTableWidget>(window,"GroupTable")->styleSheet().isEmpty() &&
          find<QTableWidget>(window,"GroupTable")->verticalHeader()->styleSheet().isEmpty(),
          "contrast selection survived theme change");
    window.hide();
    std::cout<<"PASS page visibility, rail, shortcut, request and actor identity, quota and countdown\n";
}

void testRuntime(const QJsonObject& sample)
{
    testLayout(sample,{});
    windowFrames();
    indicators();
    settings(sample);
    QList<QJsonObject> sent;
    RuntimeView page(id,[&](QJsonObject q,Done){sent<<q;});
    QJsonObject r{{"audit",true},{"epoch",5},{"canStartBroker",true}};
    auto update=[&](int bindings=0) {
        QJsonObject state{{"runtime",r},{"sessions",bindings?QJsonArray{QJsonObject{}}:QJsonArray{}}};
        page.updateState(state,true);
    };
    update();
    auto quit=find(page,"Shutdown");
    auto seconds=find<QLineEdit>(page,"PlanSeconds");
    auto mode=find<QTabBar>(page,"PlanMode");
    auto cancel=find(page,"CancelPlan");
    check(!cancel->isEnabled() && !find(page,"Standby")->isEnabled(),"invalid standby or cancel");
    find(page,"Wake")->click();
    r["executor"]=true;
    update(1);
    check(!find(page,"Standby")->isEnabled() && !find(page,"Wake")->isEnabled(),"standby with sessions");
    update();
    find(page,"Standby")->click();
    check(sent.size()==2 && sent[0]["action"]=="wake" && sent[1]["action"]=="standby","worker actions");
    sent.clear();
    for (const auto& invalid:QStringList{"-1","2592001","1.5","","3s","+1"}) {
        seconds->setText(invalid);
        check(!quit->isEnabled(),"invalid plan accepted");
    }
    seconds->setText("2592000"); quit->click();
    mode->setCurrentIndex(1); seconds->setText("80"); quit->click();
    r["idlePlan"]=80;
    update();
    check(cancel->isEnabled() && seconds->text()=="80","draft or plan lost on push");
    cancel->click();
    check(sent.size()==3 && sent[0]["action"]=="plan" && sent[0]["seconds"].toInt()==2592000 &&
          sent[1]["action"]=="idle" && sent[1]["seconds"].toInt()==80 && sent[2]["action"]=="cancelPlan","plans");
    sent.clear();
    seconds->setText("0");
    auto modal=[] {return static_cast<QDialog*>(QApplication::activeModalWidget());};
    bool defaultCancel=false;
    QTimer::singleShot(0,&page,[&] {
        auto no=find(*modal(),"CancelAction");
        defaultCancel=no->isDefault();
        no->click();
    });
    quit->click();
    check(defaultCancel && sent.isEmpty(),"cancelled shutdown");
    QTimer::singleShot(0,&page,[&] { r["epoch"]=6;update();modal()->accept(); });
    find(page,"RestartManager")->click();
    check(sent.isEmpty(),"stale restart");
    // These events never leave this test. The submit function above appends to a list only.
    for (const auto& command:QStringList{"RestartManager","Shutdown","StartBroker","StopBroker"}) {
        r["broker"]=command=="StopBroker";update();
        auto button=find(page,command);
        check(button->isEnabled(),"confirmation unavailable");
        QTimer::singleShot(0,&page,[&]{modal()->accept();});
        button->click();
    }
    check(sent.size()==4 && sent[0]["action"]=="restartManager" && sent[0]["epoch"].toInt()==6 &&
        sent[1]["action"]=="shutdown" && sent[2]["action"]=="startBroker" && sent[3]["action"]=="stopBroker",
        "runtime confirmation routing");
    sent.clear();
    SessionsView sessions(nullptr);
    sessions.send=[&](QJsonObject body){sent<<body;};
    auto table=find<QTableWidget>(sessions,"SessionList");
    auto rows=[&](const QString& target) {
        sessions.updateRows({QJsonObject{{"id",target}}},false,false,[](const char* k){return QString(k);});
        table->selectRow(0);
    };
    rows("first");
    QTimer::singleShot(0,&sessions,[&]{rows("different");modal()->accept();});
    find(sessions,"Release")->click();
    check(sent.isEmpty(),"release retargeted");
    QTimer::singleShot(0,&sessions,[&]{modal()->accept();});
    find(sessions,"Release")->click();
    check(sent.size()==1 && sent[0]["action"]=="release" && sent[0]["session"]=="different","release selection");
    std::cout<<"PASS service guards, timer bounds, plans, cancel default, changed epoch, broker, shutdown and stable release\n";
}
