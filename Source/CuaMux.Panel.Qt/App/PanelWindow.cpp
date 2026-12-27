#include "PanelWindow.h"
#include "Views/SessionsView.h"
#include "Views/Design.h"
#include "Views/Navigation.h"
#include "Views/PermissionsView.h"
#include "Views/SettingsView.h"
#include <QApplication>
#include <QBoxLayout>
#include <QCheckBox>
#include <QCloseEvent>
#include "Views/RuntimeView.h"
#include "Models/Languages.h"
#include <QComboBox>
#include <QSignalBlocker>
#include <QStyleHints>
#if QT_VERSION >= QT_VERSION_CHECK(6,10,0)
#include <QAccessibilityHints>
#endif
#include <QLabel>
#include <QMenu>
#include <QMessageBox>
#include <QPushButton>
#include <QShortcut>
#include <QTimer>

namespace CuaMux::Panel {
namespace {
QLabel* label(const char* name)
{
    auto result = new QLabel;
    result->setObjectName(name);
    result->setAccessibleIdentifier(name);
    result->setTextFormat(Qt::PlainText);
    return result;
}
} // namespace

PanelWindow::PanelWindow(Connection& link, std::unique_ptr<Tray> surface) : connection(link), tray(std::move(surface))
{
    setWindowTitle("CuaMux · Qt");
    setObjectName("CuaMuxPanel");
    setAccessibleIdentifier("CuaMuxPanel");
    resize(1152,730);
    auto body = new QWidget;
    setCentralWidget(body);
    auto shell = new QHBoxLayout(body);
    shell->setContentsMargins(12,12,18,10);
    shell->setSpacing(Design::gutter);
    auto translate = [this](const QString& key) { return text(key); };
    rail=new Navigation(translate);
    shell->addWidget(rail);
    auto layout = new QVBoxLayout;
    layout->setSpacing(12);
    shell->addLayout(layout,1);
    auto bar = new QHBoxLayout;
    bar->setSpacing(10);
    auto button = [this](const char* name, auto invoke) {
        auto b = new QPushButton(this);
        b->setObjectName(name);
        b->setAccessibleIdentifier(name);
        connect(b, &QPushButton::clicked, this, invoke);
        return b;
    };
    auto title=new QVBoxLayout;
    title->setSpacing(3);
    title->addWidget(heading=label("Heading"));
    title->addWidget(description=label("Description"));
    description->setWordWrap(true);
    description->setMinimumWidth(140);
    Design::role(description,"muted");
    bar->addLayout(title,1);
    emergency = button("Emergency", [this] {
        if (runtime.value("stopped").toBool()) recover();
        else command({{"action", "emergency"}});
    });
    pause = button("PauseAll", [this] {
        command({{"action", runtime.value("paused").toBool() ? "resume" : "pause"}});
    });
    keyHint=label("StopHotkey");
    keyHint->setAlignment(Qt::AlignCenter);
    keyHint->setWordWrap(true);
    keyHint->setMinimumWidth(150);
    keyHint->setMaximumWidth(275);
    bar->addWidget(keyHint);
    bar->addWidget(emergency);
    bar->addWidget(pause);
    hidePanel = button("Hide", [this] { command({{"action", "hide"}}); });
    Design::role(hidePanel,"slim");
    hidePanel->setIconSize({21,21});
    hidePanel->setFixedSize(38,38);
    bar->addWidget(hidePanel);
    layout->addLayout(bar);
    sessions = new SessionsView(body);
    sessions->send = [this](QJsonObject request) { command(std::move(request)); };
    rail->navigate=[this](const QString& key){ selectPage(key); reportPresence(); };
    int index=0;
    for (const QString& key:QStringList{"sessions","permissions","runtime","settings"}) {
        auto shortcut = new QShortcut(QKeySequence(QString("Alt+%1").arg(++index)),this);
        connect(shortcut,&QShortcut::activated,rail->pages.value(key),&QPushButton::click);
    }
    languages=rail->languages;
    themes=rail->themes;
    for(auto box:{languages,themes}) connect(box,&QComboBox::currentIndexChanged,this,[this]{preferences();});
    auto send = [this](QJsonObject body, Done done) { command(std::move(body),std::move(done)); };
    pages = new QStackedWidget;
    pages->addWidget(sessions);
    pages->addWidget(permissions = new PermissionsView(translate,send));
    pages->addWidget(services = new RuntimeView(translate,send));
    services->focusNavigation=[this]{ rail->pages.value("runtime")->setFocus(); };
    pages->addWidget(settings = new SettingsView(translate,send));
    layout->addWidget(pages,1);
    auto options = new QHBoxLayout;
    includeInput = named(new QCheckBox,"IncludeInput");
    options->addWidget(includeInput);
    options->addSpacing(8);
    options->addWidget(feedback = label("Feedback"),1);
    feedback->setWordWrap(true);
    shortcuts=label("WindowHint");
    Design::role(shortcuts,"muted");
    options->addWidget(shortcuts);
    layout->addLayout(options);

    connect(new QShortcut(QKeySequence(Qt::Key_Escape), this), &QShortcut::activated, this, [this] { close(); });
    tray->open=[this]{ command({{"action","show"}}); };
    tray->clicked=[this](qint64 n) { command({{"action","notification"},{"notice",n}}); };
    tray->changed=[this] {
        if (!ended && revision>=0) { updateTray(); reportPresence(); }
    };
    auto systemChanged=[this] { if (revision>=0 && !ended) appearance(language,theme); };
    connect(qApp->styleHints(),&QStyleHints::colorSchemeChanged,this,systemChanged);
#if QT_VERSION >= QT_VERSION_CHECK(6,10,0)
    connect(qApp->styleHints()->accessibility(),&QAccessibilityHints::contrastPreferenceChanged,this,systemChanged);
#endif
    auto timer = new QTimer(this);
    connect(timer, &QTimer::timeout, this, [this] {
        if (!ended && revision >= 0) {
            updateTray();
            reportPresence();
        }
    });
    timer->start(1500);
}

void PanelWindow::selectPage(const QString& target)
{
    page = rail->pages.contains(target) ? target : QStringLiteral("sessions");
    pages->setCurrentIndex(page=="permissions" ? 1 : page=="runtime" ? 2 : page=="settings" ? 3 : 0);
    rail->refresh(page,bound,pending);
    heading->setText(text(page));
    description->setText(text(page+"Text"));
    includeInput->setVisible((runtime["paused"].toBool() || page=="sessions") && !runtime["stopped"].toBool());
}

void PanelWindow::dismissReviews()
{
    for (auto w : findChildren<QDialog*>())
        if (w->objectName()=="ReviewDialog" || w->objectName()=="BrowseDialog") w->reject();
}

QString PanelWindow::text(const QString& key) const
{
    return Languages::installed().text(language,key);
}

void PanelWindow::appearance(const QString& code, const QString& preference)
{
    const bool nextDark=preference=="dark" ||
        (preference=="system" && qApp->palette().color(QPalette::Window).lightness()<128);
    bool contrast=false;
#if QT_VERSION >= QT_VERSION_CHECK(6,10,0)
    contrast=qApp->styleHints()->accessibility()->contrastPreference()==Qt::ContrastPreference::HighContrast;
#endif
    if (language==code && theme==preference && dark==nextDark && highContrast==contrast && tray->menu) return;
    language=code;
    theme=preference;
    dark=nextDark;
    highContrast=contrast;
    const QSignalBlocker ignoreLanguage(languages), ignoreTheme(themes);
    if (languages->findData(code)<0) languages->addItem(code,code);
    languages->setCurrentIndex(languages->findData(code));
    themes->setCurrentIndex(themes->findData(preference));
    for (int i=0;i<themes->count();++i) themes->setItemText(i,text(themes->itemData(i).toString()));
    Design::theme(*this,dark,contrast);
    selectPage(page);
    const auto ink=palette().color(QPalette::WindowText);
    hidePanel->setAccessibleName(text("hide"));
    hidePanel->setToolTip(text("hide"));
    hidePanel->setIcon(Design::glyph("hide",ink));
    shortcuts->setText(text("windowHint"));
    emergency->setIcon(Design::glyph("emergency",contrast?ink:QColor(Qt::white)));
    pause->setIcon(Design::glyph(runtime["paused"].toBool()?"resume":"pause",ink));
    includeInput->setText(text("input"));
    if (auto old = tray->menu) old->deleteLater();
    auto menu = tray->menu = new QMenu(this);
    menu->addAction(text("show"), this, [this] { command({{"action","show"}}); });
    trayPause=menu->addAction(text(runtime["paused"].toBool()?"resume":"pause"),pause,&QPushButton::click);
    trayEmergency=menu->addAction(text("emergency"),this,[this] { command({{"action","emergency"}}); });
    menu->addSeparator();
    trayQuit=menu->addAction(text("quit"),this,[this] {
        if (!QApplication::activeModalWidget()) {
            Review ask(this,text("quit"),text("quitAsk"));
            if (ask.acceptChanges([this](const QString& k){return text(k);},text("quit")))
                command({{"action","shutdown"}});
        }
    });
    menu->addAction(text("exit"),this,[this] { command({{"action","exit"}}); });
    menuState();
}

void PanelWindow::menuState()
{
    const bool enabled=mode!="off" && !runtime["stopped"].toBool();
    trayPause->setText(text(runtime["paused"].toBool()?"resume":"pause"));
    trayPause->setEnabled(enabled);
    trayEmergency->setEnabled(enabled);
    trayQuit->setEnabled(mode!="off");
}

void PanelWindow::preferences()
{
    if (changing || ended || revision<0) return;
    const auto code=languages->currentData().toString(), style=themes->currentData().toString();
    if (code==language && style==theme) return;
    changing=true;
    languages->setEnabled(false);
    themes->setEnabled(false);
    if (code!=language) settings->preference("gui.language",code);
    if (style!=theme) settings->preference("gui.theme",style);
    command({{"action","preferences"},{"language",code},{"theme",style}},[this,code,style](QString result,QJsonObject) {
        changing=false;
        languages->setEnabled(true);
        themes->setEnabled(true);
        if (result!="OK") {
            const QSignalBlocker ignoreLanguage(languages), ignoreTheme(themes);
            if (code!=language) settings->preference("gui.language",{});
            if (style!=theme) settings->preference("gui.theme",{});
            languages->setCurrentIndex(languages->findData(language));
            themes->setCurrentIndex(themes->findData(theme));
        }
    });
}

void PanelWindow::guide(const QJsonObject& hint)
{
    const auto id=hint["id"].toString();
    if (id.isEmpty() || id==lastGuide || hint["page"]!=page || !isVisible() ||
        QApplication::activeModalWidget() || isMinimized()) return;
    if (hint["setting"].isString()) {
        if (page!="settings" || !settings->locate(hint["setting"].toString())) return;
    } else rail->pages.value(page)->setFocus();
    lastGuide=id;
    if (!actions.uncertain()) feedback->setText(text("guided"));
}

void PanelWindow::command(QJsonObject request, Done done)
{
    if (ended || revision < 0) return;
    const auto action = request.value("action").toString();
    const bool background = action == "presence" || action == "delivered";
    if (action == "resume") {
        request.insert("includeInput", includeInput->isChecked());
        includeInput->setChecked(false);
    }
    if (!background) {
        actions.begin();
        if (!actions.uncertain()) feedback->setText(text("waitingReceipt"));
    }
    connection.sendDetailed(request, [this, background, done](QString code, QJsonObject receipt) {
        QMetaObject::invokeMethod(this, [this, background, code, receipt, done] {
            if (ended) return;
            if (background) {
                if (code != "OK") presence = {};
                return;
            }
            actions.finish(code);
            const auto failure = code == "CONTROL_BUSY" ? "controlBusy" : "failed";
            feedback->setText(actions.uncertain() ? text("resultUnknown") :
                code == "OK" ? text("receiptOk") : text(failure) + " · " + code);
            if (done) done(code,receipt);
        }, Qt::QueuedConnection);
    });
}

void PanelWindow::recover()
{
    if (dialog || !runtime.value("confirmed").toBool()) return;
    const int epoch = runtime.value("epoch").toInt();
    dialog = new QMessageBox(QMessageBox::NoIcon, text("recover"), text("recoverAsk"),
                             QMessageBox::NoButton, this);
    dialog->setOption(QMessageBox::Option::DontUseNativeDialog);
    dialog->setAttribute(Qt::WA_DeleteOnClose);
    auto yes = dialog->addButton(text("recover"), QMessageBox::AcceptRole);
    auto cancel = dialog->addButton(text("cancel"), QMessageBox::RejectRole);
    named(yes,"ConfirmRecovery");
    named(cancel,"CancelRecovery");
    dialog->setDefaultButton(cancel);
    dialog->setEscapeButton(cancel);
    connect(dialog, &QMessageBox::finished, this, [this, epoch, yes] {
        if (dialog && dialog->clickedButton() == yes && runtime.value("stopped").toBool() &&
            runtime.value("epoch").toInt() == epoch)
            command({{"action", "recover"}, {"epoch", epoch}});
    });
    dialog->open();
}

void PanelWindow::reportPresence()
{
    if (ended || revision < 0) return;
    const bool visible = isVisible() && !isMinimized();
    QJsonObject next{{"action", "presence"}, {"page", page}, {"notice", revision},
                     {"focused", visible && (isActiveWindow() || (QApplication::activeModalWidget() && isAncestorOf(QApplication::activeModalWidget())))},
                     {"visible", visible}, {"trayReady", tray->ready()}};
    if (presence != next) {
        presence = next;
        command(next);
    }
}

void PanelWindow::updateTray()
{
    const bool available=tray->ready();
    hidePanel->setEnabled(available);
    if (!available && !isVisible() && mode=="tray") showMinimized();
    const auto serial=notice["serial"].toInteger();
    const auto delivered=tray->notify(serial,text("notice").replace("{0}",QString::number(notice["count"].toInt())));
    if (delivered) command({{"action","delivered"},{"notice",delivered}});
}

void PanelWindow::apply(const QJsonObject& state)
{
    if (ended) return;
    const auto next = state.value("revision").toInteger();
    if (next < revision) return;
    const bool navigate = next != revision;
    revision = next;
    const auto view = state.value("view").toObject();
    const auto rows = view.value("sessions").toArray();
    const auto previousEpoch = runtime.value("epoch");
    runtime = view.value("runtime").toObject();
    const bool stopped = runtime.value("stopped").toBool(), paused = runtime.value("paused").toBool();
    if (dialog && (!stopped || previousEpoch != runtime.value("epoch"))) dialog->reject();
    if (previousEpoch != runtime.value("epoch") || (navigate && revision>0 && state["mode"]!="window") ||
        runtime["locked"].toBool()) dismissReviews();
    mode=state["mode"].toString();
    notice=state["notice"].toObject();
    const bool translated = language!=state["language"].toString() || theme!=state["theme"].toString();
    appearance(state.value("language").toString(), state.value("theme").toString());
    const auto translate=[this](const QString& k){return text(k);};
    const auto visual=trayVisual(view,translate);
    const bool counts=bound!=rows.size() || pending!=visual.pending;
    bound=int(rows.size());
    pending=visual.pending;
    if (navigate || counts) selectPage(navigate?state["page"].toString():page);
    if (visual.icon!=iconName) {
        iconName=visual.icon;
        setWindowIcon(QIcon(QCoreApplication::applicationDirPath()+"/Assets/Icons/"+iconName+".ico"));
    }
    if (mode=="off" && notice.isEmpty()) tray->remove();
    else tray->update(visual);
    updateTray();
    services->updateState(view,tray->ready());
    rail->updateStatus(runtime);
    keyHint->setText(hotkeyText(runtime,translate));
    menuState();
    settings->setEnabled(!stopped && !runtime["locked"].toBool());
    settings->updateState(state,translated);
    permissions->updateState(state,translated);
    if (paused!=pause->property("resume").toBool()) {
        pause->setProperty("resume",paused);
        pause->setIcon(Design::glyph(paused?"resume":"pause",palette().color(QPalette::WindowText)));
    }
    emergency->setText(text(stopped ? "recover" : "emergency"));
    emergency->setEnabled(!stopped || (runtime.value("confirmed").toBool() && !runtime.value("locked").toBool()));
    pause->setText(text(paused ? "resume" : "pause"));
    pause->setEnabled(!stopped);
    includeInput->setEnabled(!stopped);
    includeInput->setVisible((paused || page=="sessions") && !stopped);
    if (stopped) includeInput->setChecked(false);
    sessions->updateRows(rows, stopped, paused, [this](auto key) { return text(key); });
    if (navigate) {
        if (state.value("mode") == "window") {
            const bool focus = state.value("focus").toBool();
            setAttribute(Qt::WA_ShowWithoutActivating, !focus);
            if (isMinimized()) showNormal(); else show();
            if (focus) { raise(); activateWindow(); }
        } else {
            if (dialog) dialog->reject();
            if (mode=="off" || tray->ready()) hide(); else showMinimized();
        }
    }
    guide(state["guide"].toObject());
    reportPresence();
}

void PanelWindow::changeEvent(QEvent* event)
{
    QMainWindow::changeEvent(event);
    if (event->type() == QEvent::ActivationChange || event->type() == QEvent::WindowStateChange)
        QTimer::singleShot(0, this, [this] { reportPresence(); });
}

void PanelWindow::closeEvent(QCloseEvent* event)
{
    if (ended) return;
    event->ignore();
    if (tray->ready()) command({{"action", "hide"}}); else showMinimized();
}

void PanelWindow::disconnected()
{
    if (ended) return;
    ended = true;
    dismissReviews();
    setEnabled(false);
    if (dialog) dialog->reject();
    tray->remove();
    const bool warn = actions.uncertainOnDisconnect() && isVisible() && !isMinimized();
    if (warn) feedback->setText(text("resultUnknown"));
    QTimer::singleShot(warn ? 1500 : 0, qApp, &QCoreApplication::quit);
}

} // namespace CuaMux::Panel
