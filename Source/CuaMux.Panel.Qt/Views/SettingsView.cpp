#include "SettingsView.h"
#include "Design.h"
#include "GroupView.h"
#include <QApplication>
#include "Models/Languages.h"
#include "HotkeyRecorder.h"
#include <QJsonDocument>
#include <QListWidget>
#include <QDesktopServices>
#include <QFileDialog>
#include <QMenu>
#include <QShortcut>
#include <QWidgetAction>
#include <QPlainTextEdit>
#include <QScrollBar>
#include <QSignalBlocker>
#include <QTimer>

namespace CuaMux::Panel {
SettingsView::SettingsView(Text translate, Submit send) : t(std::move(translate)),submit(std::move(send))
{
    auto layout = new QVBoxLayout(this);
    layout->setContentsMargins(0,0,0,0);
    layout->setSpacing(10);
    nav = named(new QTabBar, "SettingTabs");
    nav->setExpanding(false);
    nav->setDrawBase(false);
    nav->setUsesScrollButtons(true);
    nav->setElideMode(Qt::ElideNone);
    layout->addWidget(nav);
    for (int direction : {-1,1}) {
        auto key=new QShortcut(QKeySequence(direction==1?"Ctrl+Tab":"Ctrl+Shift+Tab"),this);
        key->setContext(Qt::WidgetWithChildrenShortcut);
        connect(key,&QShortcut::activated,this,[this,direction] {
            const int count=nav->count();
            if (!count) return;
            nav->setCurrentIndex((nav->currentIndex()+count+direction)%count);
            nav->setFocus();
        });
    }
    stack = new QStackedWidget;
    scroll = new QScrollArea;
    scroll->setWidgetResizable(true);
    scroll->setFrameShape(QFrame::NoFrame);
    groups = new GroupView(t,submit);
    stack->addWidget(scroll);
    stack->addWidget(groups);
    layout->addWidget(stack,1);
    auto footer = new QHBoxLayout;
    footer->addWidget(summary=named(plain({}),"ChangeSummary"),1);
    help=named(new QPushButton,"SettingsHelp");
    auto popup=new QMenu(help);
    auto entry=new QWidgetAction(popup);
    instructions=plain({});
    instructions->setMinimumWidth(400);
    instructions->setMaximumWidth(530);
    instructions->setMargin(12);
    entry->setDefaultWidget(instructions);
    popup->addAction(entry);
    help->setMenu(popup);
    footer->addWidget(help);
    refresh = addButton(footer,"RefreshSettings",{},this,[this]{reload();});
    apply = addButton(footer,"ApplySettings",{},this,[this]{commit(false);});
    save = addButton(footer,"SaveSettings",{},this,[this]{commit(true);});
    Design::role(save,"primary");
    layout->addLayout(footer);
    groups->dirtyChanged = [this] { buttons(); };
    connect(nav,&QTabBar::currentChanged,this,[this](int at){
        if (at<0 || at>=tabs.size()) return;
        tab=tabs[at];
        scroll->verticalScrollBar()->setValue(0);
        redraw();
    });
}

void SettingsView::updateState(const QJsonObject& state, bool translated)
{
    const auto model=state["settings"].toObject();
    const bool changed=draft.read(model);
    if (changed) {
        logs=model["logs"].toString();
        screenshots=model["screenshots"].toString();
    }
    groups->updateState(state,translated);
    if ((!changed && !translated) || draft.tabs.isEmpty()) return;
    auto available = draft.tabs;
    available.append("groups");
    if (available!=tabs) {
        const QSignalBlocker block(nav);
        tabs=available;
        while (nav->count()) nav->removeTab(0);
        for (const auto& key : tabs) nav->addTab(t("tab."+key).replace("&","&&"));
        if (!tabs.contains(tab)) tab=tabs.first();
        nav->setCurrentIndex(int(tabs.indexOf(tab)));
    }
    redraw();
}

bool SettingsView::locate(const QString& key)
{
    if (sending || !draft.fields.contains(key)) return false;
    const int index=int(tabs.indexOf(draft.fields.value(key)["tab"].toString()));
    if (index<0) return false;
    nav->setCurrentIndex(index);
    auto field=scroll->widget()->findChild<QWidget*>("Setting."+key);
    if (!field) return false;
    scroll->ensureWidgetVisible(field);
    field->setFocus();
    return true;
}

void SettingsView::redraw()
{
    nav->setAccessibleName(t("settings"));
    stack->setCurrentWidget(tab=="groups" ? static_cast<QWidget*>(groups) : scroll);
    help->setText(t("moreSettings"));
    help->setAccessibleDescription(t("configHelp"));
    instructions->setText(t("configHelp"));
    refresh->setText(t("refreshSettings"));
    apply->setText(t("applySettings"));
    save->setText(t("saveSettings"));
    apply->setToolTip(t("applySettingsHint"));
    save->setToolTip(t("saveSettingsHint"));
    refresh->setToolTip(t("refreshSettingsHint"));
    apply->setVisible(tab!="groups");
    save->setVisible(tab!="groups");
    buttons();
    if (tab=="groups") return;
    const auto offset=scroll->verticalScrollBar()->value();
    const auto focus = focusWidget() ? focusWidget()->objectName() : QString();
    const bool restore = isVisible() && focus.startsWith("Setting.");
    auto body = named(new QWidget, "Fields");
    auto list = new QVBoxLayout(body);
    list->setContentsMargins(0,0,2,0);
    list->setSpacing(Design::gutter);
    QVBoxLayout* section=nullptr;
    QString group;
    for (const auto& key : draft.order) {
        const auto f = draft.fields.value(key);
        if (f["tab"]!=tab) continue;
        if (!section || group!=f["group"].toString()) {
            section=Design::sheet(list);
            group=f["group"].toString();
            auto title = new QHBoxLayout;
            auto name = plain(t("group."+group));
            Design::role(name,"section");
            title->addWidget(name,1);
            auto reset=addButton(title,"Reset."+group,t("resetGroup"),this,[this,group]{
                draft.resetGroup(group);
                redraw();
            });
            Design::role(reset,"link");
            reset->setIcon(Design::glyph("reset",Design::ink(*this,true)));
            reset->setToolTip(t("resetHint"));
            section->addLayout(title);
            if (group=="feedback") {
                auto cues=new QHBoxLayout;
                cues->addWidget(plain(t("previewSound")));
                for (const QString& id : QStringList{"notification","emergencyStop","resume","warning"}) {
                    auto play=addButton(cues,"Preview."+id,t("preview."+id),this,[this,id] {
                        submit({{"action","previewSound"},{"id",id}},{});
                    });
                    play->setAccessibleName(t("previewSound")+" "+play->text());
                }
                section->addLayout(cues);
            }
        }
        auto rule=named(new QFrame,"Separator");
        rule->setFixedHeight(1);
        section->addWidget(rule);
        auto row = new QHBoxLayout;
        row->setSpacing(18);
        auto keyName = t("opt."+key);
        auto effect = f["effect"].toString();
        if (effect=="restart") keyName+=" · "+t("restartOnly");
        if (effect=="next") keyName+=" · "+t("nextUse");
        if (draft.conflict(key)) keyName+=" · "+t("settingsConflict");
        const auto note = t("desc."+key);
        auto title = plain(keyName);
        Design::role(title,"field");
        auto desc=plain(note);
        Design::role(desc,"muted");
        auto prompt=new QVBoxLayout;
        prompt->setSpacing(3);
        prompt->addWidget(title);
        prompt->addWidget(desc);
        prompt->setAlignment(Qt::AlignVCenter);
        row->addLayout(prompt,3);
        auto control = named(editor(f),"Setting."+key);
        control->setMinimumWidth(125);
        control->setAccessibleName(keyName);
        const auto values = t("currentValue")+f["current"].toString()+"   ·   "+t("savedValue")+f["saved"].toString();
        control->setAccessibleDescription(note+"  "+values);
        control->setToolTip(values+"\n"+t("defaultValue")+f["default"].toString());
        title->setToolTip(key+"\n"+control->toolTip());
        auto edit = new QVBoxLayout;
        edit->setSpacing(4);
        if (key=="emergencyStop.hotkey" && qobject_cast<QLineEdit*>(control)) {
            auto input=new QHBoxLayout;
            input->addWidget(control,1);
            input->addWidget(named(new HotkeyRecorder(t,static_cast<QLineEdit*>(control)),"RecordHotkey"));
            edit->addLayout(input);
        } else {
            edit->addWidget(control);
            if (f["kind"]=="directory" || f["kind"]=="library") pathButtons(edit,static_cast<QLineEdit*>(control),f);
        }
        auto live = named(plain(values),"Values."+key);
        Design::role(live,"muted");
        live->setTextInteractionFlags(Qt::TextSelectableByMouse);
        live->setFocusPolicy(Qt::NoFocus);
        edit->addWidget(live);
        row->addLayout(edit,2);
        section->addLayout(row);
    }
    list->addStretch();
    scroll->setUpdatesEnabled(false);
    if (auto old=scroll->takeWidget()) { old->hide(); old->deleteLater(); }
    scroll->setWidget(body);
    scroll->verticalScrollBar()->setValue(offset);
    if (restore) if (auto w=body->findChild<QWidget*>(focus)) w->setFocus();
    scroll->setUpdatesEnabled(true);
}

void SettingsView::pathButtons(QVBoxLayout* edit,QLineEdit* field,const QJsonObject& f)
{
    const auto key=f["key"].toString();
    const bool library=f["kind"]=="library";
    auto row=new QHBoxLayout;
    edit->addLayout(row);
    auto browse=addButton(row,"Browse."+key,t("browse"),field,[this,field,library] {
        auto picker=named(new QFileDialog(this,field->accessibleName()),"BrowseDialog");
        picker->setAttribute(Qt::WA_DeleteOnClose);
        picker->setFileMode(library?QFileDialog::ExistingFile:QFileDialog::Directory);
        if (library) picker->setNameFilter("DLL (*.dll)");
        else picker->setOption(QFileDialog::ShowDirsOnly);
        const int version=draft.version;
        // Tie the callback to the actual editor. A new state may have replaced it.
        connect(picker,&QFileDialog::fileSelected,field,[this,field,version](const QString& selected) {
            if (draft.version==version && isEnabled() && field->isVisible() && !selected.isEmpty())
                field->setText(QDir::toNativeSeparators(selected));
        });
        picker->open();
    });
    browse->setAccessibleName(t("browse")+" · "+field->accessibleName());
    if (library) return;
    // Never pass the draft or the saved value to the desktop shell.
    const auto path=key=="logsDirectory"?logs:key=="screenshotsDirectory"?screenshots:QString();
    auto open=addButton(row,"Open."+key,t("openDirectory"),field,[this,path] {
        if (!QDir().mkpath(path) || !QFileInfo(path).isDir() || !QDesktopServices::openUrl(QUrl::fromLocalFile(path)))
            summary->setText(t("openFailed"));
    });
    open->setAccessibleName(t("openDirectory")+" · "+field->accessibleName());
    open->setEnabled(!path.isEmpty() && !path.startsWith(':') && QDir::isAbsolutePath(path));
    open->setToolTip(path);
}

QWidget* SettingsView::editor(const QJsonObject& f)
{
    const auto key=f["key"].toString(), kind=f["kind"].toString(), value=draft.value(key);
    auto update = [this,key](const QString& v){ draft.edit(key,v); buttons(); };
    if (kind=="toggle") {
        auto box = new QCheckBox(t("value."+value));
        box->setChecked(value=="true");
        connect(box,&QCheckBox::toggled,this,[this,box,update](bool on) {
            const QString v = on ? "true" : "false";
            box->setText(t("value."+v));
            update(v);
        });
        return box;
    }
    if (kind=="choice") {
        auto select = new QComboBox;
        if (key=="gui.language") {
            const auto& languages=Languages::installed();
            for (const auto& code : languages.codes()) select->addItem(languages.name(code),code);
        } else for (const auto& v : strings(f["choices"].toArray())) select->addItem(t("value."+v),v);
        int index=select->findData(value);
        if (index<0) { index=select->count(); select->addItem(value,value); }
        select->setCurrentIndex(index);
        connect(select,&QComboBox::currentIndexChanged,this,[update,select](int){
            update(select->currentData().toString());
        });
        return select;
    }
    if (kind=="rules" || kind=="multiple") {
        auto b = new QPushButton(kind=="rules" ? t("editRules") : value);
        connect(b,&QPushButton::clicked,this,[this,f]{choose(f);});
        return b;
    }
    auto field=new QLineEdit(value);
    field->setMaxLength(1024);
    if (kind=="number") field->setPlaceholderText(QString("%1 – %2").arg(f["min"].toInt()).arg(f["max"].toInt()));
    connect(field,&QLineEdit::textChanged,this,update);
    return field;
}

void SettingsView::choose(const QJsonObject& f)
{
    const auto key=f["key"].toString();
    const bool rules=f["kind"]=="rules";
    Review ask(this,t("opt."+key),t(rules?"ruleHint":"desc."+key));
    const auto was=draft.version;
    const auto old=draft.value(key);
    if (!rules) {
        QList<QCheckBox*> checks;
        for (const auto& v : strings(f["choices"].toArray())) {
            auto check = named(new QCheckBox(t("ability."+v)),v);
            check->setChecked(old.split(',').contains(v));
            checks.append(check);
            ask.box->addWidget(check);
        }
        if (!ask.acceptChanges(t) || was!=draft.version) return;
        QStringList selected;
        for (auto c : checks) if (c->isChecked()) selected << c->objectName();
        draft.edit(key,selected.join(','));
    } else {
        auto chosen=QJsonDocument::fromJson(old.toUtf8()).object();
        auto choices=strings(f["choices"].toArray());
        auto options=strings(draft.fields.value("requests.operation")["choices"].toArray());
        auto table=named(new QTableWidget(int(choices.size()),2),"RuleTable");
        tableStyle(table);
        table->setMinimumSize(510,335);
        table->setHorizontalHeaderLabels({t("ruleAction"),t("mode")});
        table->setColumnWidth(0,240);
        ask.box->addWidget(table,1);
        for (int i=0; i<choices.size(); ++i) {
            const auto k=choices[i];
            table->setItem(i,0,cell(t("rule."+k)));
            auto select=new QComboBox;
            select->setAccessibleName(t("rule."+k));
            select->addItem(t("value.inherit"),"");
            for (const auto& v : options) select->addItem(t("value."+v),v);
            select->setCurrentIndex(select->findData(chosen[k].toString()));
            centerTableChoice(select);
            table->setCellWidget(i,1,select);
        }
        if (!ask.acceptChanges(t) || was!=draft.version) return;
        for (int i=0; i<choices.size(); ++i) {
            auto c=static_cast<QComboBox*>(table->cellWidget(i,1));
            if (c->currentIndex()==0) chosen.remove(choices[i]);
            if (c->currentIndex()>0) chosen[choices[i]]=c->currentData().toString();
        }
        draft.edit(key,QString::fromUtf8(QJsonDocument(chosen).toJson(QJsonDocument::Compact)));
    }
    redraw();
}

void SettingsView::buttons()
{
    for (int i=0; i<tabs.size(); ++i) {
        const int n = tabs[i]=="groups" ? int(groups->dirty()) : draft.count(tabs[i]);
        nav->setTabText(i,t("tab."+tabs[i]).replace("&","&&") + (n ? QString(" (%1)").arg(n) : QString()));
    }
    refresh->setEnabled(!sending);
    if (tab=="groups") { summary->setText(t("groupSaveHint")); return; }
    auto a=draft.changes(tab,false), s=draft.changes(tab,true);
    const auto issue=draft.issue(tab,true);
    apply->setEnabled(!sending && !a.isEmpty() && draft.issue(tab,false).isEmpty());
    save->setEnabled(!sending && !s.isEmpty() && issue.isEmpty());
    int restart=0;
    for (auto v : s) if (draft.fields.value(v.toObject()["key"].toString())["effect"]=="restart") ++restart;
    summary->setText(issue.isEmpty() ?
        t("changeSummary").replace("{0}",QString::number(a.size())).replace("{1}",QString::number(s.size()))
                          .replace("{2}",QString::number(restart)) :
        (draft.conflict(issue)?t("settingsConflict"):t("invalidField"))+" "+t("opt."+issue));
}

void SettingsView::commit(bool persist)
{
    const auto edits=draft.changes(tab,persist);
    if (sending || edits.isEmpty() || !draft.issue(tab,persist).isEmpty()) return;
    const auto was=draft.version;
    const QString action=persist?"saveSettings":"applySettings";
    Review ask(this,t(action),t(action+"Hint"));
    QStringList lines;
    for (auto v : edits) {
        const auto key=v.toObject()["key"].toString();
        lines << t("opt."+key)+"   "+draft.fields.value(key)[persist?"saved":"current"].toString()+" → "+v.toObject()["value"].toString();
    }
    auto list=named(new QPlainTextEdit(lines.join('\n')),"EditList");
    list->setAccessibleName(t("diffSummary"));
    list->setReadOnly(true);
    list->setMinimumWidth(485);
    list->setMaximumHeight(190);
    ask.box->addWidget(list);
    if (!ask.acceptChanges(t,t(action))) return;
    if (was!=draft.version || edits!=draft.changes(tab,persist) || !isEnabled()) { summary->setText(t("staleEdit")); return; }
    sending=true;
    buttons();
    submit({{"action",action},{"version",was},{"changes",edits}},[this](QString code,QJsonObject) {
        sending=false;
        buttons();
        if (code=="CONFIG_CHANGED") {
            summary->setText(t("settingsConflict"));
            submit({{"action","refreshSettings"}},{});
        }
    });
}

void SettingsView::reload()
{
    if (sending) return;
    const auto page=tab;
    if (page=="groups" ? groups->dirty() : draft.count(page)>0) {
        Review ask(this,t("refreshSettings"),t("refreshSettingsHint"));
        if (!ask.acceptChanges(t)) return;
    }
    if (page=="groups") { groups->resetDraft(); buttons(); return; }
    sending=true;
    stack->setEnabled(false);
    buttons();
    submit({{"action","refreshSettings"}},[this,page](QString code,QJsonObject) {
        sending=false;
        stack->setEnabled(true);
        if (code=="OK") draft.clear(page);
        redraw();
    });
}
} // namespace CuaMux::Panel
