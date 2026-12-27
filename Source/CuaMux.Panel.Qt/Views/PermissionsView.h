#pragma once
#include "Ui.h"

namespace CuaMux::Panel {
class PermissionsView final : public QWidget {
public:
    PermissionsView(Text translate, Submit send);
    void updateState(const QJsonObject& state, bool translated);
private:
    Text t;
    Submit submit;
    QTableWidget *actors, *tickets;
    QLabel *summary, *message;
    QList<QPushButton*> actions;
    QJsonObject snapshot, document;
    qint64 focusedRevision=-1;
    bool busy = false;
    QString notice;
    void showAccessNotice(const QString& key);
    void updateActions();
    void invoke(const QString& action);
    bool approve(QJsonObject& request, const QJsonObject& ticket);
    bool grant(QJsonObject& request, const QJsonObject& actor);
};
} // namespace CuaMux::Panel
