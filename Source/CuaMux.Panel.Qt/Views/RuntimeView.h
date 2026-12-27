#pragma once
#include "Ui.h"
class QTabBar;
class QLineEdit;

namespace CuaMux::Panel {
class RuntimeView final : public QWidget {
public:
    RuntimeView(Text translate, Submit send);
    void updateState(const QJsonObject& view, bool trayReady);
    std::function<void()> focusNavigation;
private:
    Text t;
    Submit submit;
    QJsonObject r;
    QHash<QString,QLabel*> labels, values;
    QHash<QString,QLabel*> icons;
    QColor iconColor;
    QPushButton *restartPanel, *exitPanel;
    QLabel *health, *schedule, *hint;
    QTabBar* mode;
    QLineEdit* seconds;
    QPushButton *startBroker, *stopBroker, *standby, *wake, *cancel, *quit, *restart;
    void confirm(const QString& key, const QString& action, QPushButton* sender);
    int delay() const;
    void validate();
};
} // namespace CuaMux::Panel
