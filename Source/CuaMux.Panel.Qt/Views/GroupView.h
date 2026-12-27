#pragma once
#include "Ui.h"
#include <QCheckBox>
#include <QComboBox>
#include <QLineEdit>

namespace CuaMux::Panel {
class GroupView final : public QWidget {
public:
    GroupView(Text translate, Submit send);
    void updateState(const QJsonObject& state, bool translated);
    bool dirty() const;
    std::function<void()> dirtyChanged;
    void resetDraft();
private:
    Text t;
    Submit submit;
    QJsonObject panel, base, doc;
    bool notifiedDirty = false;
    QJsonArray fields, actors;
    bool profiles = true, sending = false, conflict = false;
    int epoch = 0;
    QSet<QString> expanded;
    QList<Column> cols;
    QList<QPushButton*> buttons;
    QCheckBox *pending, *hideEmpty;
    QLineEdit* filter;
    QComboBox* initial;
    QLabel *hint, *details;
    QTableWidget* grid;
    QPushButton *save, *batch, *expand, *rename, *remove;
    QJsonArray rows() const;
    void rebuild();
    void status();
    void toggle(int row, int col);
    void toggleCategory(int col);
    void editRow(bool create);
    void eraseRow();
    void batchPending();
    void suggestions();
    void preview();
    void review(const QJsonObject& draft, const QJsonArray& impacts);
};
} // namespace CuaMux::Panel
