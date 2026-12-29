#include "PanelWindow.h"
#if defined(Q_OS_LINUX)
#include "Platforms/Linux/LinuxLink.h"
#else
#include "Platforms/Windows/WindowsLink.h"
#endif
#include <QApplication>
#include <QTimer>
#include <QSemaphore>
#include <atomic>

using namespace CuaMux::Panel;

int main(int argc, char** argv)
{
    if (argc != 2 || QByteArrayView(argv[1]) != "--panel") return 2;
    try {
        // No UI or public command mode before verifying the Manager and its generation.
#if defined(Q_OS_LINUX)
        Connection connection(connectLinuxPanel());
#else
        Connection connection(connectWindowsPanel());
#endif
        QApplication app(argc, argv);
        app.setQuitOnLastWindowClosed(false);
        // Bound only the stream of full state frames. Receipts and stop commands
        // have independent workers and never wait behind a busy GUI thread.
        QSemaphore updates(2);
        std::atomic_bool quitting{false};
        PanelWindow window(connection);
        QTimer timer;
        QObject::connect(&timer, &QTimer::timeout, &window, [&] { connection.expire(); });
        timer.start(1000);
        connection.start([&](QJsonObject state) {
            updates.acquire();
            if (quitting) throw ProtocolError("CLOSED");
            QMetaObject::invokeMethod(&window, [&window, &updates, state = std::move(state)] {
                updates.release();
                window.apply(state);
            }, Qt::QueuedConnection);
        }, [&window] {
            QMetaObject::invokeMethod(&window, &PanelWindow::disconnected, Qt::QueuedConnection);
        });
        const auto result = app.exec();
        quitting = true;
        updates.release();
        connection.stop();
        return result;
    } catch (...) { return 3; }
}
