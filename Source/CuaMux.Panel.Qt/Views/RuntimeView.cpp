#include "RuntimeView.h"
#include "Design.h"
#include "Models/Indicators.h"
#include <QTabBar>
#include <QLineEdit>
#include <QRegularExpression>
#include <QScrollArea>

namespace CuaMux::Panel {
RuntimeView::RuntimeView(Text translate, Submit send) : t(std::move(translate)),submit(std::move(send))
{
    auto root = new QVBoxLayout(this);
    root->setContentsMargins(0,0,0,0);
    auto scroll = new QScrollArea;
    scroll->setFrameShape(QFrame::NoFrame);
    scroll->setWidgetResizable(true);
    root->addWidget(scroll);
    auto content = named(new QWidget,"Fields");
    auto layout = new QVBoxLayout(content);
    layout->setContentsMargins(0,0,2,0);
    layout->setSpacing(Design::gutter);
    auto label=[this](const QString& key,const QString& role) {
        auto field=plain({});
        Design::role(field,role);
        labels.insert(key,field);
        return field;
    };
    auto value=[this](const QString& key,const QString& role) {
        auto field=named(plain({}),"Metric."+key);
        Design::role(field,role);
        values.insert(key,field);
        return field;
    };
    auto metrics=new QHBoxLayout;
    metrics->setSpacing(Design::gutter);
    layout->addLayout(metrics);
    for (const auto& key:QStringList{"status","queue","idleTime"}) {
        auto card=Design::sheet(metrics,key=="queue"?6:5);
        auto title=new QHBoxLayout;
        auto icon=new QLabel;
        icons.insert(key,icon);
        title->addWidget(icon);
        title->addWidget(label(key,"muted"),1);
        card->addLayout(title);
        card->addWidget(value(key,"metric"));
    }

    auto split=new QHBoxLayout;
    split->setSpacing(Design::gutter);
    layout->addLayout(split);
    auto service=Design::sheet(split,1);
    auto protection=Design::sheet(split,1);
    auto top=new QHBoxLayout;
    top->addWidget(label("executorGroup","section"),1);
    wake = addButton(top,"Wake",{},this,[this]{ submit({{"action","wake"}},{}); });
    standby = addButton(top,"Standby",{},this,[this]{ submit({{"action","standby"}},{}); });
    service->addLayout(top);
    auto groupTitle=label("protectionGroup","section");
    groupTitle->setMinimumHeight(34);
    protection->addWidget(groupTitle);
    auto item=[&](QVBoxLayout* box,const QString& key) {
        auto row=new QHBoxLayout;
        row->addWidget(label(key,"muted"),1);
        auto data=value(key,"field");
        data->setAlignment(Qt::AlignRight|Qt::AlignVCenter);
        row->addWidget(data,1);
        box->addLayout(row);
    };
    for (const auto& key:QStringList{"worker","broker","highWorker"}) item(service,key);
    for (const auto& key:QStringList{"environment","listener","coverage"}) item(protection,key);
    service->addWidget(label("standbyHint","muted"));
    protection->setAlignment(Qt::AlignTop);
    auto broker=new QHBoxLayout;
    startBroker = addButton(broker,"StartBroker",{},this,[this]{confirm("startBroker","startBroker",startBroker);});
    stopBroker = addButton(broker,"StopBroker",{},this,[this]{confirm("stopBroker","stopBroker",stopBroker);});
    broker->addStretch();
    service->addLayout(broker);
    protection->addWidget(health=named(plain({}),"Health"));
    protection->addStretch();
    auto manager=Design::sheet(layout);
    auto plan = new QHBoxLayout;
    plan->addWidget(label("managerGroup","section"));
    plan->addSpacing(10);
    plan->addWidget(schedule = named(plain({}),"Schedule"),1);
    cancel = addButton(plan,"CancelPlan",{},this,[this]{submit({{"action","cancelPlan"}},{});});
    manager->addLayout(plan);
    auto edit = new QHBoxLayout;
    edit->addWidget(mode = named(new QTabBar,"PlanMode"));
    mode->setDrawBase(false);
    mode->setExpanding(false);
    mode->addTab(QString());
    mode->addTab(QString());
    seconds = named(new QLineEdit("0"),"PlanSeconds");
    seconds->setMaximumWidth(115);
    edit->addWidget(seconds);
    edit->addWidget(label("seconds","muted"));
    edit->addStretch();
    quit = addButton(edit,"Shutdown",{},this,[this] {
        const int n = delay();
        if (n==0) confirm("quit","shutdown",quit);
        if (n>0 && !r["stopped"].toBool())
            submit({{"action",mode->currentIndex()==1?"idle":"plan"},{"seconds",n}},{});
    });
    restart = addButton(edit,"RestartManager",{},this,[this]{confirm("restartManager","restartManager",restart);});
    Design::role(quit,"primary");
    manager->addLayout(edit);
    manager->addWidget(hint=named(plain({}),"PlanHint"));
    auto panel=Design::sheet(layout);
    auto controls=new QHBoxLayout;
    auto title=new QVBoxLayout;
    title->setSpacing(3);
    title->addWidget(label("panelGroup","section"));
    title->addWidget(label("note","muted"));
    controls->addLayout(title,1);
    restartPanel=addButton(controls,"RestartPanel",{},this,[this]{submit({{"action","restartPanel"}},{});});
    exitPanel=addButton(controls,"ExitPanel",{},this,[this]{submit({{"action","exit"}},{});});
    panel->addLayout(controls);
    layout->setStretch(0,3);
    layout->setStretch(1,6);
    layout->setStretch(2,4);
    layout->setStretch(3,2);
    scroll->setWidget(content);
    connect(seconds,&QLineEdit::textChanged,this,[this]{validate();});
}

void RuntimeView::confirm(const QString& key, const QString& action, QPushButton* sender)
{
    const auto epoch = r.value("epoch");
    Review ask(this,t(key),t(key+"Ask"));
    if (!ask.acceptChanges(t,t(key)) || !sender->isEnabled() || r["epoch"]!=epoch) return;
    QJsonObject request{{"action",action}};
    if (action=="restartManager") request["epoch"]=epoch;
    submit(request,{});
}

int RuntimeView::delay() const
{
    static const QRegularExpression digits(R"(\A[0-9]+\z)");
    bool valid = false;
    const auto input=seconds->text().trimmed();
    const int n=input.toInt(&valid);
    return valid && digits.match(input).hasMatch() && n<=2592000 ? n : -1;
}

void RuntimeView::validate()
{
    const int n=delay();
    Design::role(hint,n<0?"warning":"muted");
    hint->setText(t(n<0?"secondsError":n==0?"shutdownHelp":"planHelp"));
    quit->setText(t(n>0?"setTimer":"quit"));
    quit->setEnabled(n==0 || (n>0 && !r["stopped"].toBool()));
}

void RuntimeView::updateState(const QJsonObject& view, bool trayReady)
{
    r=view["runtime"].toObject();
    auto flag = [this](const char* name){return r[name].toBool();};
    for (auto i=labels.begin();i!=labels.end();++i) i.value()->setText(t(i.key()=="status"?"managerStatus":i.key()));
    const auto color=Design::ink(*this,true);
    if (iconColor!=color) {
        iconColor=color;
        for(auto i=icons.begin();i!=icons.end();++i)
            i.value()->setPixmap(Design::glyph(i.key(),color).pixmap(22,22));
    }
    restartPanel->setText(t("restartPanel"));
    exitPanel->setText(t("exit"));
    auto metric = [this](const QString& key,const QString& value){
        values[key]->setText(value);
        values[key]->setAccessibleName(t(key)+"  "+value);
    };
    auto service = [&](const char* name){return t(flag(name)?"online":"offline");};
    metric("worker",service("executor"));
    metric("broker",flag("starting")?t("busy"):service("broker"));
    metric("highWorker",service("elevatedExecutor"));
    metric("listener",flag("hook")?t(r["source"]=="elevated"?"brokerListener":r["source"].toString()):t("inactive"));
    metric("coverage",t(r["coverage"].toString()));
    const int active=r["active"].toInt(), queued=r["queued"].toInt();
    metric("queue",t("queueValue").replace("{0}",QString::number(active)).replace("{1}",QString::number(queued)));
    metric("status",t(runState(r)));
    metric("idleTime",QString::number(r["idleSeconds"].toInt())+" "+t("seconds"));
    metric("environment",t(flag("simulated")?"mock":"live"));
    health->setText(t(!flag("audit")?"audit":flag("checkTarget")?"uncertain":flag("stopFault")?"stopFault":
                      !trayReady?"trayFailed":"safetyHint"));
    Design::role(health,!flag("audit") || flag("checkTarget") || flag("stopFault") || !trayReady ? "warning":"muted");
    for (const auto& key:QStringList{"worker","broker","highWorker"})
        Design::role(values[key],values[key]->text()==t("online")?"positive":"field");
    const auto plan = planText(r,t);
    schedule->setText(plan.isEmpty()?t("none"):plan);
    cancel->setEnabled(!plan.isEmpty());
    cancel->setText(t("clearPlan"));
    mode->setAccessibleName(t("mode"));
    mode->setTabText(0,t("after"));
    mode->setTabText(1,t("idle"));
    seconds->setAccessibleName(t("shutdown")+" · "+t("seconds"));
    const bool stopped=flag("stopped"), locked=flag("locked"), broker=flag("broker")||flag("starting");
    const bool canWake=!stopped && !flag("executor") && !locked;
    const bool canStandby=!stopped && flag("executor") && active+queued==0 && view["sessions"].toArray().isEmpty();
    if (focusNavigation && ((!canWake && wake->hasFocus()) || (!canStandby && standby->hasFocus()))) focusNavigation();
    wake->setText(t("wake"));
    wake->setEnabled(canWake);
    standby->setText(t("standby"));
    standby->setToolTip(t("standbyHint"));
    standby->setEnabled(canStandby);
    startBroker->setText(t("startBroker"));
    startBroker->setEnabled(!stopped && !broker && flag("canStartBroker") && flag("audit"));
    stopBroker->setText(t("stopBroker"));
    stopBroker->setEnabled(broker);
    restart->setText(t("restartManager"));
    restart->setEnabled(!stopped && !locked && !flag("starting") && !active);
    validate();
}
} // namespace CuaMux::Panel
