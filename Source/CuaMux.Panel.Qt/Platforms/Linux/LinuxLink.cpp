#include "LinuxLink.h"
#include "Checks.h"
#include <QDir>
#include <QFileInfo>
#include <QRegularExpression>
#include <QUuid>
#include <cerrno>
#include <cstring>
#include <poll.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/un.h>
#include <unistd.h>

namespace CuaMux::Panel {
namespace {
using Detail::require;

struct Channel {
    int fd = -1;
    Channel() = default;
    Channel(const Channel&) = delete;
    Channel& operator=(const Channel&) = delete;
    ~Channel() { if (fd >= 0) ::close(fd); }

    void attach(const QByteArray& path, pid_t parent)
    {
        sockaddr_un address{};
        address.sun_family = AF_UNIX;
        require(size_t(path.size()) < sizeof(address.sun_path), "INVALID_BOOTSTRAP");
        std::memcpy(address.sun_path, path.constData(), path.size());
        fd = ::socket(AF_UNIX, SOCK_STREAM | SOCK_CLOEXEC, 0);
        require(fd >= 0 && ::connect(fd, reinterpret_cast<sockaddr*>(&address), sizeof(address)) == 0, "DISCONNECTED");
        ucred peer{};
        socklen_t size = sizeof(peer);
        require(::getsockopt(fd, SOL_SOCKET, SO_PEERCRED, &peer, &size) == 0 && size == sizeof(peer) &&
                peer.pid == parent && peer.uid == ::getuid() && ::getppid() == parent, "WRONG_PEER");
    }
};

void waitFor(int fd, short events, bool idle)
{
    pollfd watched{fd, events, 0};
    int result;
    do { result = ::poll(&watched, 1, idle ? -1 : 9000); } while (result < 0 && errno == EINTR);
    require(result > 0 && (watched.revents & events), "DISCONNECTED");
}

QStringList bootstrap()
{
    struct stat input{};
    require(::getuid() != 0 && ::getuid() == ::geteuid() && ::fstat(STDIN_FILENO, &input) == 0 &&
            S_ISFIFO(input.st_mode), "WRONG_PEER");
    QByteArray line;
    while (line.size() < 192) {
        char c;
        waitFor(STDIN_FILENO, POLLIN, false);
        require(::read(STDIN_FILENO, &c, 1) == 1, "INVALID_BOOTSTRAP");
        if (c == '\n') break;
        line += c;
    }
    const auto text = QString::fromLatin1(line);
    const auto prefix = QString("/run/user/%1/cuamux-").arg(::getuid());
    static const QRegularExpression format(R"(\A[a-f0-9]{32} [1-9][0-9]{0,9} [a-f0-9]{32} [a-f0-9]{32}\z)");
    require(text.startsWith(prefix) && format.match(text.mid(prefix.size())).hasMatch(), "INVALID_BOOTSTRAP");
    return text.split(' ');
}

class LinuxLink final : public Link {
    Channel data, control;
    bool handshaking = true;
public:
    LinuxLink()
    {
        const auto fields = bootstrap();
        const pid_t pid = fields[1].toInt();
        require(pid > 1 && pid == ::getppid() && ::getsid(pid) == ::getsid(0), "WRONG_PEER");
        const auto here = QFileInfo(QFileInfo("/proc/self/exe").symLinkTarget()).absoluteDir();
        const auto expected = QDir::cleanPath(here.absoluteFilePath("../../CuaMux.Client/" +
            here.dirName() + "/CuaMux.Client"));
        require(QFileInfo(QString("/proc/%1/exe").arg(pid)).symLinkTarget() == expected, "WRONG_PEER");
        data.attach(fields[0].toLatin1() + "/data", pid);
        control.attach(fields[0].toLatin1() + "/control", pid);
        scope = {fields[2], fields[3]};
        const auto id = QUuid::createUuid().toString(QUuid::Id128);
        write(encode({Kind::Hello, id, {{"channel", "panel"}, {"version", Detail::schema().value("version")}}}, scope));
        receive(Kind::Welcome, [this](int count, bool first) { return read(false, count, first); }, scope, id);
        handshaking = false;
    }

    QByteArray read(bool state, int count, bool first) override
    {
        const int fd = state ? control.fd : data.fd;
        QByteArray buffer(count, Qt::Uninitialized);
        for (int at = 0; at < count;) {
            waitFor(fd, POLLIN, first && !at && !handshaking);
            const auto n = ::recv(fd, buffer.data() + at, count - at, MSG_DONTWAIT);
            if (n < 0 && (errno == EINTR || errno == EAGAIN)) continue;
            require(n > 0, "DISCONNECTED");
            at += int(n);
        }
        return buffer;
    }
    void write(const QByteArray& bytes) override
    {
        for (qsizetype at = 0; at < bytes.size();) {
            waitFor(data.fd, POLLOUT, false);
            const auto n = ::send(data.fd, bytes.constData() + at, bytes.size() - at, MSG_NOSIGNAL | MSG_DONTWAIT);
            if (n < 0 && (errno == EINTR || errno == EAGAIN)) continue;
            require(n > 0, "DISCONNECTED");
            at += n;
        }
    }
    void cancel() noexcept override
    {
        // Wake both readers before the connection joins them and closes their descriptors.
        ::shutdown(data.fd, SHUT_RDWR);
        ::shutdown(control.fd, SHUT_RDWR);
    }
};
} // namespace

std::unique_ptr<Link> connectLinuxPanel() { return std::make_unique<LinuxLink>(); }
} // namespace CuaMux::Panel
