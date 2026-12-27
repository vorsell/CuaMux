#pragma once
#include "Ui.h"
#include <QComboBox>

namespace CuaMux::Panel {
class Navigation final : public QWidget {
public:
    explicit Navigation(Text translate);
    QComboBox *languages,*themes;
    QHash<QString,QPushButton*> pages;
    std::function<void(QString)> navigate;
    void refresh(const QString& page,int sessions,int pending);
    void updateStatus(const QJsonObject& runtime);
private:
    Text t;
    QLabel *logo,*brand,*status,*environment,*plan;
    QWidget* fields;
    QPushButton *collapse,*appearance;
    QHash<QString,QLabel*> counts;
    QString selected;
    QJsonObject latest;
    void layoutRail();
};
} // namespace CuaMux::Panel
