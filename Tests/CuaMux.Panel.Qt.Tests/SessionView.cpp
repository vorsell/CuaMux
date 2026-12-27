#include "Views/SessionsView.h"
#include "App/ActionFeedback.h"
#include <QApplication>
#include <QPushButton>
#include <QTableWidget>
#include <iostream>
#include <stdexcept>

using namespace CuaMux::Panel;

// No Manager, pipes, desktop input or platform calls. Exercise the same view on all systems.
void testSessionView()
{
    auto check = [](bool ok) { if (!ok) throw std::runtime_error("session view state or target mismatch"); };
    SessionsView view(nullptr);
    auto table = view.findChild<QTableWidget*>("SessionList");
    auto pause = view.findChild<QPushButton*>("SessionPause");
    auto resume = view.findChild<QPushButton*>("SessionResume");
    check(table && pause && resume);
    QJsonObject sent;
    view.send = [&](QJsonObject command) { sent = std::move(command); };
    const QJsonObject a{{"id", "a"}, {"owner", "Lab"}, {"target", "Editor"}};
    QJsonObject b{{"id", "b"}, {"owner", "Lab"}, {"target", "Editor"}};
    const auto text = [](const char* key) { return QString::fromLatin1(key); };
    view.updateRows({a, b}, false, false, text);
    check(!pause->isEnabled() && !resume->isEnabled());
    table->setCurrentCell(0, 0);
    check(view.selectedId() == "a");
    table->selectionModel()->select(table->model()->index(1, 1), QItemSelectionModel::ClearAndSelect);
    check(table->currentRow() == 0 && view.selectedId() == "b" && pause->isEnabled());
    view.updateRows({a, b}, false, false, text);
    check(view.selectedId() == "b");
    pause->click();
    check(sent.value("session") == "b" && sent.value("action") == "pause");
    b.insert("paused", true);
    view.updateRows({b, a}, false, false, text);
    check(view.selectedId() == "b" && !pause->isEnabled() && resume->isEnabled());
    resume->click();
    check(sent.value("session") == "b" && sent.value("action") == "resume");
    view.updateRows({b, a}, true, false, text);
    check(!pause->isEnabled() && !resume->isEnabled());
    view.updateRows({a}, false, false, text);
    check(view.selectedId().isEmpty() && !pause->isEnabled());
    view.updateRows({}, false, false, text);
    check(table->rowCount() == 0);
    ActionFeedback actions;
    actions.begin();
    actions.begin();
    check(actions.uncertainOnDisconnect() && !actions.uncertain());
    actions.finish("RESULT_UNKNOWN");
    actions.finish("OK");
    check(actions.uncertain() && actions.uncertainOnDisconnect());
    actions.begin();
    actions.finish("OK");
    check(!actions.uncertainOnDisconnect());
    std::cout << "PASS pending and unknown receipt feedback across disconnect\n";
    std::cout << "PASS session view: targets, selection without focus, reorder, stop and removal\n";
}

#ifdef CUAMUX_VIEW_FIXTURE
int main(int argc, char** argv)
{
    QApplication app(argc, argv);
    testSessionView();
}
#endif
