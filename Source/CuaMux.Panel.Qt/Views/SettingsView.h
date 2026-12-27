#pragma once
#include "Ui.h"
#include "Models/SettingsDraft.h"
#include <QScrollArea>
#include <QStackedWidget>
#include <QTabBar>
#include <QLineEdit>

namespace CuaMux::Panel {
class GroupView;
class SettingsView final : public QWidget {
public:
    SettingsView(Text translate, Submit send);
    void preference(const QString& key,const QString& value) { draft.preference(key,value); }
    bool locate(const QString& key);
    void updateState(const QJsonObject& state, bool translated);
private:
    Text t;
    QString logs, screenshots;
    QPushButton* help;
    QLabel* instructions;
    Submit submit;
    SettingsDraft draft;
    QString tab;
    QStringList tabs;
    QTabBar* nav;
    QStackedWidget* stack;
    GroupView* groups;
    QScrollArea* scroll;
    QLabel* summary;
    QPushButton *apply, *save, *refresh;
    bool sending = false;
    void redraw();
    void buttons();
    QWidget* editor(const QJsonObject& f);
    void choose(const QJsonObject& f);
    void pathButtons(QVBoxLayout* edit,QLineEdit* field,const QJsonObject& f);
    void commit(bool persist);
    void reload();
};
} // namespace CuaMux::Panel
