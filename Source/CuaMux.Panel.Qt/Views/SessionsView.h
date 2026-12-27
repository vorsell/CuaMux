#pragma once
#include <QJsonArray>
#include <QJsonObject>
#include <QWidget>
#include <functional>

class QLabel;
class QPushButton;
class QTableWidget;

namespace CuaMux::Panel {

class SessionsView final : public QWidget {
public:
    using Translate = std::function<QString(const char*)>;
    explicit SessionsView(QWidget* parent);
    void updateRows(const QJsonArray& sessions, bool stopped, bool paused, const Translate& text);
    std::function<void(QJsonObject)> send;
    QString selectedId() const;
private:
    QTableWidget* table;
    QLabel* summary;
    QPushButton *pause, *resume, *release;
    Translate translate;
    bool blocked = true;
    int selectedRow() const;
    void selection();
};

} // namespace CuaMux::Panel
