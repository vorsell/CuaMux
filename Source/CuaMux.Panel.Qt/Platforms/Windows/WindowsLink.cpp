#define NOMINMAX
#include <windows.h>
#include <tlhelp32.h>
#include "WindowsLink.h"
#include "Checks.h"
#include <QDir>
#include <QFileInfo>
#include <QRegularExpression>
#include <QUuid>

namespace CuaMux::Panel {
namespace {
using Detail::require;
struct Close {
    void operator()(HANDLE h) const noexcept { if (h && h != INVALID_HANDLE_VALUE) CloseHandle(h); }
};
using Handle = std::unique_ptr<void, Close>;

Handle eventHandle()
{
    Handle event(CreateEventW(nullptr, TRUE, FALSE, nullptr));
    require(bool(event), "EVENT_FAILED");
    return event;
}

QString image(HANDLE process)
{
    std::wstring path(32768, L'\0');
    DWORD size = DWORD(path.size());
    require(QueryFullProcessImageNameW(process, 0, path.data(), &size), "IMAGE_UNKNOWN");
    return QDir::fromNativeSeparators(QString::fromWCharArray(path.data(), int(size)));
}

QByteArray ordinaryUser(HANDLE process)
{
    HANDLE raw = nullptr;
    require(OpenProcessToken(process, TOKEN_QUERY, &raw), "TOKEN_UNKNOWN");
    Handle token(raw);
    TOKEN_ELEVATION info{};
    DWORD size = 0;
    require(GetTokenInformation(raw, TokenElevation, &info, sizeof(info), &size) && !info.TokenIsElevated,
            "PRIVILEGE_MISMATCH");
    GetTokenInformation(raw, TokenUser, nullptr, 0, &size);
    require(size >= sizeof(TOKEN_USER) && size <= 65536, "TOKEN_UNKNOWN");
    QByteArray storage(size, 0);
    require(GetTokenInformation(raw, TokenUser, storage.data(), size, &size), "TOKEN_UNKNOWN");
    const auto sid = reinterpret_cast<TOKEN_USER*>(storage.data())->User.Sid;
    require(IsValidSid(sid), "TOKEN_UNKNOWN");
    return QByteArray(static_cast<const char*>(sid), GetLengthSid(sid));
}

DWORD actualParent()
{
    Handle snapshot(CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0));
    PROCESSENTRY32W row{};
    row.dwSize = sizeof(row);
    require(snapshot.get() != INVALID_HANDLE_VALUE && Process32FirstW(snapshot.get(), &row), "PARENT_UNKNOWN");
    do {
        if (row.th32ProcessID == GetCurrentProcessId()) return row.th32ParentProcessID;
    } while (Process32NextW(snapshot.get(), &row));
    throw ProtocolError("PARENT_UNKNOWN");
}

Handle verifyParent(DWORD pid)
{
    require(pid != 0 && pid == actualParent(), "WRONG_PARENT");
    Handle parent(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, FALSE, pid));
    DWORD managerSession = 0, mine = 0;
    require(parent && ProcessIdToSessionId(pid, &managerSession) &&
            ProcessIdToSessionId(GetCurrentProcessId(), &mine) && mine == managerSession &&
            ordinaryUser(parent.get()) == ordinaryUser(GetCurrentProcess()), "WRONG_PEER");
    const auto directory = QFileInfo(image(GetCurrentProcess())).absoluteDir();
    const auto expected = QDir::cleanPath(directory.absoluteFilePath(
        "../../CuaMux.Client/" + directory.dirName() + "/CuaMux.Client.exe"));
    require(image(parent.get()).compare(expected, Qt::CaseInsensitive) == 0 &&
            WaitForSingleObject(parent.get(), 0) == WAIT_TIMEOUT, "WRONG_IMAGE");
    return parent;
}

Handle openPipe(const QString& name, DWORD pid)
{
    const auto path = (QStringLiteral("\\\\.\\pipe\\") + name).toStdWString();
    Handle pipe(CreateFileW(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
                            FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, nullptr));
    ULONG server = 0;
    require(pipe.get() != INVALID_HANDLE_VALUE && GetNamedPipeServerProcessId(pipe.get(), &server) &&
            server == pid, "WRONG_SERVER");
    return pipe;
}

QStringList bootstrap()
{
    HANDLE input = GetStdHandle(STD_INPUT_HANDLE);
    require(GetFileType(input) == FILE_TYPE_PIPE, "NO_BOOTSTRAP");
    QByteArray line;
    const auto deadline = GetTickCount64() + 9000;
    while (line.size() < 256 && GetTickCount64() < deadline) {
        DWORD available = 0;
        require(PeekNamedPipe(input, nullptr, 0, nullptr, &available, nullptr), "SHORT_BOOTSTRAP");
        if (!available) { Sleep(10); continue; }
        char c;
        DWORD count = 0;
        require(ReadFile(input, &c, 1, &count, nullptr) && count == 1, "SHORT_BOOTSTRAP");
        if (c == '\n') {
            if (line.endsWith('\r')) line.chop(1);
            const auto text = QString::fromLatin1(line);
            static const QRegularExpression format(
                R"(\ACuaMux-[a-f0-9]{32} [1-9][0-9]{0,9} [a-f0-9]{32} [a-f0-9]{32}\z)");
            require(format.match(text).hasMatch(), "INVALID_BOOTSTRAP");
            return text.split(' ');
        }
        line.append(c);
    }
    throw ProtocolError("INVALID_BOOTSTRAP");
}

// Each pipe direction has exactly one owner. Keep the OVERLAPPED and its buffer
// alive until the OS acknowledges completion, including cancellation.
class WindowsLink final : public Link {
    Handle parent, data, control;
    Handle stopped = eventHandle();
    Handle receiveDone = eventHandle(), stateDone = eventHandle(), writeDone = eventHandle();
    bool handshaking = true;

    void transfer(HANDLE pipe, HANDLE done, char* buffer, int left, bool writing, bool idle)
    {
        while (left > 0) {
            require(WaitForSingleObject(stopped.get(), 0) == WAIT_TIMEOUT &&
                    WaitForSingleObject(parent.get(), 0) == WAIT_TIMEOUT, "CLOSED");
            OVERLAPPED op{};
            op.hEvent = done;
            require(ResetEvent(done), "EVENT_FAILED");
            const BOOL ok = writing ? WriteFile(pipe, buffer, DWORD(left), nullptr, &op)
                                    : ReadFile(pipe, buffer, DWORD(left), nullptr, &op);
            DWORD count = 0;
            if (!ok) {
                require(GetLastError() == ERROR_IO_PENDING, "DISCONNECTED");
                HANDLE wait[] = {stopped.get(), parent.get(), done};
                if (WaitForMultipleObjects(3, wait, FALSE, idle && !handshaking ? INFINITE : 9000) != WAIT_OBJECT_0 + 2) {
                    CancelIoEx(pipe, &op);
                    GetOverlappedResult(pipe, &op, &count, TRUE);
                    throw ProtocolError("CANCELLED");
                }
            }
            require(GetOverlappedResult(pipe, &op, &count, TRUE) && count > 0 && count <= DWORD(left), "SHORT_IO");
            idle = false;
            left -= int(count);
            buffer += count;
        }
    }
public:
    WindowsLink()
    {
        const auto fields = bootstrap();
        const DWORD pid = fields[1].toUInt();
        parent = verifyParent(pid);
        data = openPipe(fields[0] + "-Data", pid);
        control = openPipe(fields[0] + "-Control", pid);
        scope = {fields[2], fields[3]};
        const auto id = QUuid::createUuid().toString(QUuid::Id128);
        write(encode({Kind::Hello, id, {{"channel", "panel"}, {"version", Detail::schema().value("version")}}}, scope));
        receive(Kind::Welcome, [this](int count, bool first) { return read(false, count, first); }, scope, id);
        handshaking = false;
    }
    QByteArray read(bool state, int count, bool first) override
    {
        QByteArray buffer(count, Qt::Uninitialized);
        transfer(state ? control.get() : data.get(), state ? stateDone.get() : receiveDone.get(),
                 buffer.data(), count, false, first);
        return buffer;
    }
    void write(const QByteArray& bytes) override
    {
        transfer(data.get(), writeDone.get(), const_cast<char*>(bytes.constData()), int(bytes.size()), true, false);
    }
    void cancel() noexcept override { SetEvent(stopped.get()); }
};
} // namespace

std::unique_ptr<Link> connectWindowsPanel() { return std::make_unique<WindowsLink>(); }
} // namespace CuaMux::Panel
