#pragma once
#include "ActionFeedback.h"
#include "Views/Ui.h"
#include <QStackedWidget>
#include "Connection.h"
#include <QMainWindow>
#include <QPointer>
#include "Tray.h"
class QComboBox;

class QLabel;
class QPushButton;
class QCheckBox;
class QMessageBox;

namespace CuaMux::Panel {
class Navigation;
class SessionsView;
class SettingsView;
class PermissionsView;
class RuntimeView;

class PanelWindow final : public QMainWindow {
public:
    explicit PanelWindow(Connection& connection, std::unique_ptr<Tray> surface = createTray());
    void apply(const QJsonObject& state);
    void disconnected();
protected:
    void closeEvent(QCloseEvent* event) override;
    void changeEvent(QEvent* event) override;
private:
    Connection& connection;
    std::unique_ptr<Tray> tray;
    QJsonObject presence, runtime, notice;
    QString mode, lastGuide;
    bool highContrast=false, dark=false;
    bool changing=false;
    int bound=0, pending=0;
    QComboBox *languages, *themes;
    QAction *trayPause, *trayEmergency, *trayQuit;
    QLabel *keyHint,*description,*shortcuts;
    Navigation* rail;
    RuntimeView* services;
    QString language, theme, iconName;
    qint64 revision = -1;
    bool ended = false;
    ActionFeedback actions;
    QLabel *heading, *feedback;
    QPushButton *emergency, *pause, *hidePanel;
    QCheckBox* includeInput;
    SessionsView* sessions;
    SettingsView* settings;
    PermissionsView* permissions;
    QStackedWidget* pages;
    QString page = "sessions";
    void selectPage(const QString& target);
    void dismissReviews();
    QPointer<QMessageBox> dialog;
    QString text(const QString& key) const;
    void command(QJsonObject body, Done done = {});
    void reportPresence();
    void recover();
    void appearance(const QString& code, const QString& preference);
    void updateTray();
    void menuState();
    void preferences();
    void guide(const QJsonObject& hint);
};
} // namespace CuaMux::Panel
