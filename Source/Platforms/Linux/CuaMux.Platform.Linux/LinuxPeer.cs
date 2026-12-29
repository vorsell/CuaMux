using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using CuaMux.Contracts;

[assembly: SupportedOSPlatform("linux")]

namespace CuaMux.Platform.Linux;

public static class LinuxPeer
{
    [DllImport("libc")] private static extern uint getuid();
    [DllImport("libc")] private static extern uint geteuid();
    [DllImport("libc")] private static extern int getppid();
    [DllImport("libc")] private static extern int getsid(int pid);
    [DllImport("libc")] private static extern uint umask(uint mask);

    public static uint User => getuid();
    public static int Parent => getppid();

    public static void RequireStandardUser()
    {
        Protocol.Require(OperatingSystem.IsLinux() && User != 0 && User == geteuid(), "STANDARD_PROCESS_REQUIRED");
        umask(0x3f); // 0077, including logs, settings and child endpoints.
    }

    // A new SSH login has its own audit session. On systems without login auditing
    // narrow the boundary to the POSIX session, never to the whole machine.
    public static string Login(int pid)
    {
        var id = uint.Parse(File.ReadAllText($"/proc/{pid}/sessionid").Trim());
        if (id != uint.MaxValue) return $"audit-{id}";
        int session = getsid(pid);
        Protocol.Require(session > 0, "WRONG_PEER");
        return $"sid-{session}";
    }

    public static string Sibling(string project)
    {
        var here = new DirectoryInfo(AppContext.BaseDirectory);
        return Path.GetFullPath(Path.Combine(here.FullName, "..", "..", project, here.Name, project));
    }

    public static void Check(Socket socket, string image, int? expectedPid = null)
    {
        // Linux SOL_SOCKET / SO_PEERCRED returns struct ucred {pid_t, uid_t, gid_t}.
        Span<byte> cred = stackalloc byte[12];
        Protocol.Require(socket.GetRawSocketOption(1, 17, cred) == cred.Length, "WRONG_PEER");
        int pid = BitConverter.ToInt32(cred);
        Protocol.Require(pid > 0 && (expectedPid == null || expectedPid == pid) &&
            BitConverter.ToUInt32(cred[4..]) == User &&
            Login(pid) == Login(Environment.ProcessId) &&
            new FileInfo($"/proc/{pid}/exe").LinkTarget == image, "WRONG_PEER");
    }

    public static Socket Listen(UnixDomainSocketEndPoint address, int backlog)
    {
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(address);
            listener.Listen(backlog);
            return listener;
        }
        catch { listener.Dispose(); throw; }
    }
}
