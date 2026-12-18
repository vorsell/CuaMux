using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

// One controller, one UAC prompt, one fixed TC binary, six window verbs and an optional stop chord.
// Secrets travel on inherited stdin and a single SID-restricted local pipe.
internal static class ElevationHost
{
    const string Pinned = "73b1ed678ff994ba91d963f92099137e9222079220e33c1c7d7918edb25ad0f7";
    static readonly string Self = Assembly.GetExecutingAssembly().Location;
    static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(SafePipeHandle h, out int id);
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(SafePipeHandle h, out int id);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr h, int access, out IntPtr token);
    [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr token, int kind, IntPtr info, int size, out int used);
    [DllImport("iphlpapi.dll")] static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int kind, int reserved);

    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, int kind);
    [DllImport("user32.dll", SetLastError=true)] static extern bool ShowWindowAsync(IntPtr window, int cmd);
    [DllImport("user32.dll", SetLastError=true)] static extern bool PostMessageW(IntPtr window, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError=true)] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, int flags);
    [DllImport("kernel32.dll")] static extern IntPtr CreateJobObject(IntPtr attrs, string name);
    [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int kind, IntPtr info, int size);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    // The host is compiled x64. Its handle is non-inheritable and held for the
    // lifetime of the child. Closing it on a host crash also terminates TC.
    static IntPtr GuardChild(Process child)
    {
        IntPtr job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) throw new Win32Exception();
        const int size = 144; // JOBOBJECT_EXTENDED_LIMIT_INFORMATION on x64
        var buffer = Marshal.AllocHGlobal(size);
        try {
            Marshal.Copy(new byte[size], 0, buffer, size);
            Marshal.WriteInt32(buffer, 16, 0x2000); // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (!SetInformationJobObject(job, 9, buffer, size) || !AssignProcessToJobObject(job, child.Handle))
                throw new Win32Exception();
            return job;
        } catch { CloseHandle(job); throw; }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    static string Window(string[] f)
    {
        if (f.Length != 11 || f[0] != "WINDOW") return "DENIED";
        IntPtr window = new IntPtr(long.Parse(f[3]));
        int pid, tid = GetWindowThreadProcessId(window, out pid);
        if (window == IntPtr.Zero || GetAncestor(window, 2) != window || tid == 0 ||
            tid != int.Parse(f[6]) || pid != int.Parse(f[4])) return "GONE";
        var cls = new StringBuilder(256);
        if (GetClassName(window, cls, cls.Capacity) == 0 || Convert.ToBase64String(Utf8.GetBytes(cls.ToString())) != f[7])
            return "GONE";
        using (var target = Process.GetProcessById(pid)) {
            if (target.SessionId != Process.GetCurrentProcess().SessionId ||
                target.StartTime.ToFileTimeUtc() != long.Parse(f[5])) return "GONE";
            bool sent;
            int a = int.Parse(f[8]), b = int.Parse(f[9]);
            long now = (DateTime.UtcNow.Ticks - 621355968000000000L) / 10000;
            if (long.Parse(f[10]) <= now) return "EXPIRED";
            int check;
            if (GetWindowThreadProcessId(window, out check) != tid || check != pid) return "GONE";
            const int flags = 0x4000 | 0x10 | 4;
            switch (f[2]) {
                case "minimize": sent = ShowWindowAsync(window, 6); break;
                case "maximize": sent = ShowWindowAsync(window, 3); break;
                case "restore": sent = ShowWindowAsync(window, 9); break;
                case "close": sent = PostMessageW(window, 0x10, IntPtr.Zero, IntPtr.Zero); break;
                case "resize":
                    if (a < 1 || b < 1 || a > 16384 || b > 16384) return "DENIED";
                    sent = SetWindowPos(window, IntPtr.Zero, 0, 0, a, b, flags | 2); break;
                case "move-window":
                    if (a < -32000 || b < -32000 || a > 32000 || b > 32000) return "DENIED";
                    sent = SetWindowPos(window, IntPtr.Zero, a, b, 0, 0, flags | 1); break;
                default: return "DENIED";
            }
            return sent ? "SENT" : Marshal.GetLastWin32Error() == 5 ? "DENIED" : "FAILED";
        }
    }

    static void WindowLoop(StreamReader input, TextWriter output)
    {
        string request;
        using (var self = Process.GetCurrentProcess())
        using (var hotkey = new ElevatedStop(output, self.Id, Integrity(self)))
        while ((request = input.ReadLine()) != null && request != "stop") {
            if (request.StartsWith("HOTKEY ", StringComparison.Ordinal)) {
                if (!hotkey.Handle(request)) return;
                continue;
            }
            if (request.Length > 2048 || !request.StartsWith("WINDOW ")) return;
            string[] fields = request.Split(' ');
            long id;
            if (fields.Length != 11 || !long.TryParse(fields[1], out id)) return;
            string result;
            try { result = Window(fields); } catch { result = "FAILED"; }
            output.WriteLine("WINDOW " + id + " " + result);
        }
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    // This query takes no window or PID from the caller. Only the current
    // foreground can be sampled. The Manager rechecks it before using the reply.
    internal static string ForegroundLevel()
    {
        const string unknown = "0 0";
        IntPtr window = GetForegroundWindow();
        int pid;
        if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out pid) == 0) return unknown;
        IntPtr process = OpenProcess(0x1000, false, pid);
        if (process == IntPtr.Zero) return unknown;
        try {
            int rid = TokenLevel(process);
            return GetForegroundWindow() == window ? pid + " " + rid : unknown;
        } catch { return unknown; }
        finally { CloseHandle(process); }
    }

    static int Integrity(Process p)
    {
        int rid = TokenLevel(p.Handle);
        if (rid < 12288) throw new UnauthorizedAccessException();
        return rid;
    }

    static int TokenLevel(IntPtr process)
    {
        IntPtr token;
        if (!OpenProcessToken(process, 8, out token)) throw new UnauthorizedAccessException();
        var info = Marshal.AllocHGlobal(256);
        try {
            int used;
            if (!GetTokenInformation(token, 25, info, 256, out used)) throw new UnauthorizedAccessException();
            var sid = new SecurityIdentifier(Marshal.ReadIntPtr(info)).Value;
            return int.Parse(sid.Substring(sid.LastIndexOf('-') + 1));
        } finally { Marshal.FreeHGlobal(info); CloseHandle(token); }
    }

    // Check the loopback listener before sending any authenticated SDK request.
    static bool Listening(int port, int pid)
    {
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 3, 0);
        if (size < 4) return false;
        var buf = Marshal.AllocHGlobal(size);
        try {
            if (GetExtendedTcpTable(buf, ref size, false, 2, 3, 0) != 0) return false;
            int count = Marshal.ReadInt32(buf);
            for (int i = 0; i < count; i++) {
                int offset = 4 + i * 24;
                int local = Marshal.ReadInt32(buf, offset + 4);
                int n = Marshal.ReadByte(buf, offset + 8) * 256 + Marshal.ReadByte(buf, offset + 9);
                if (n == port && local == 0x0100007f && Marshal.ReadInt32(buf, offset + 20) == pid) return true;
            }
            return false;
        } finally { Marshal.FreeHGlobal(buf); }
    }

    static void RunService(StreamReader input, StreamWriter output)
    {
        int port = int.Parse(input.ReadLine());
        string token = input.ReadLine();
        string file = input.ReadLine();
        if (port < 1024 || port > 65535 || token.Length != 64 ||
            !System.Text.RegularExpressions.Regex.IsMatch(token, "^[a-f0-9]+$") ||
            !System.Text.RegularExpressions.Regex.IsMatch(file, @"^[a-zA-Z]:\\.+\.exe$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ||
            Path.GetFullPath(file) != file || new DriveInfo(file.Substring(0,3)).DriveType != DriveType.Fixed)
            throw new InvalidDataException();
        using (var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var hash = SHA256.Create()) {
            if (BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant() != Pinned)
                throw new InvalidDataException();
            string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TCM-High-" + Guid.NewGuid().ToString("N"));
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            Directory.CreateDirectory(home, security);
            var info = new ProcessStartInfo(file, "serve --listen 127.0.0.1:" + port +
                " --quic-port 0 --no-mcp --no-driver --no-access-log --cursor-probe false") {
                WorkingDirectory = Environment.SystemDirectory, UseShellExecute = false,
                RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true
            };
            var env = info.EnvironmentVariables;
            env.Clear();
            foreach (string k in new[]{"SystemRoot","WINDIR","USERPROFILE","LOCALAPPDATA","APPDATA","TEMP","TMP","ProgramData"})
                env[k] = Environment.GetEnvironmentVariable(k);
            env["PATH"] = Environment.SystemDirectory;
            env["CUA_ENV_TOKEN"] = token;
            env["CUA_TELEMETRY"] = "0";
            env["DO_NOT_TRACK"] = "1";
            env["NO_PROXY"] = "127.0.0.1,localhost";
            env["CUA_HOME"] = home;
            env["CUA_ENV_DATA_DIR"] = Directory.CreateDirectory(Path.Combine(home, "data")).FullName;
            env["CUA_ENV_LOG_DIR"] = Directory.CreateDirectory(Path.Combine(home, "logs")).FullName;
            try {
              using (var child = Process.Start(info)) {
                IntPtr job = IntPtr.Zero;
                try {
                    job = GuardChild(child);
                    child.BeginErrorReadLine();
                    child.BeginOutputReadLine();
                    int level = Integrity(child);
                    // Do not issue a blocking read on the same pipe handle before READY.
                    var deadline = Stopwatch.StartNew();
                    while (!Listening(port, child.Id)) {
                        if (child.WaitForExit(50) || deadline.ElapsedMilliseconds > 15000) throw new IOException();
                    }
                    output.WriteLine("READY " + child.Id + " " + level);
                    var done = new ManualResetEvent(false);
                    var watch = new Thread(() => {
                        try { WindowLoop(input, TextWriter.Synchronized(output)); } catch (IOException) {} finally { done.Set(); }
                    });
                    watch.IsBackground = true;
                    watch.Start();
                    while (!done.WaitOne(200) && !child.HasExited) {}
                } finally {
                    if (job != IntPtr.Zero) CloseHandle(job);
                    if (!child.HasExited && !child.WaitForExit(500)) { child.Kill(); child.WaitForExit(2000); }
                }
              }
            } finally {
                // Do not recurse into or remove any unexpected content.
                try {
                    string data = Path.Combine(home, "data");
                    if ((File.GetAttributes(home) & FileAttributes.ReparsePoint) == 0 &&
                        (File.GetAttributes(data) & FileAttributes.ReparsePoint) == 0) {
                        File.Delete(Path.Combine(data, "machine-seal.key"));
                        Directory.Delete(data);
                        Directory.Delete(Path.Combine(home, "logs"));
                        Directory.Delete(home);
                    }
                } catch (IOException) {} catch (UnauthorizedAccessException) {}
            }
        }
    }

    static void Serve(string[] args)
    {
        Integrity(Process.GetCurrentProcess());
        int controller = int.Parse(args[1]);
        string name = "tcm-elevation-" + Guid.ParseExact(args[2], "N").ToString("N");
        using (var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification)) {
            pipe.Connect(5000);
            int peer;
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out peer) || peer != controller ||
                !String.Equals(Process.GetProcessById(peer).MainModule.FileName, Self, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException();
            var writer = new StreamWriter(pipe, Utf8) { AutoFlush=true };
            try { RunService(new StreamReader(pipe, Utf8), writer); }
            catch { try { writer.WriteLine("ERR HIGH_START_FAILED"); } catch {} }
        }
    }

    static void Controller()
    {
        Console.InputEncoding = Utf8;
        Console.OutputEncoding = Utf8;
        var acl = new PipeSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
        string nonce = Guid.NewGuid().ToString("N");
        using (var pipe = new NamedPipeServerStream("tcm-elevation-" + nonce, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, acl)) {
            var connecting = pipe.BeginWaitForConnection(null, null);
            var info = new ProcessStartInfo(Self, "host " + Process.GetCurrentProcess().Id + " " + nonce) {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Environment.SystemDirectory
            };
            using (var host = Process.Start(info)) {
                if (!connecting.AsyncWaitHandle.WaitOne(10000)) throw new IOException();
                pipe.EndWaitForConnection(connecting);
                int peer;
                if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out peer) || peer != host.Id)
                    throw new UnauthorizedAccessException();
                var writer = new StreamWriter(pipe, Utf8) { AutoFlush=true };
                var reader = new StreamReader(pipe, Utf8);
                for (int i = 0; i < 3; i++) writer.WriteLine(Console.ReadLine() ?? "");
                var watch = new Thread(() => {
                    try {
                        string line;
                        while ((line = Console.ReadLine()) != null && line.Length <= 2048) writer.WriteLine(line);
                        writer.WriteLine("stop");
                    } catch {}
                });
                watch.IsBackground = true;
                watch.Start();
                string reply;
                while ((reply = reader.ReadLine()) != null) Console.WriteLine(reply);
                host.WaitForExit(2000);
            }
        }
    }

    static int Main(string[] args)
    {
        try {
            if (args.Length == 0) Controller();
            else if (args.Length == 3 && args[0] == "host") Serve(args);
            else return 2;
            return 0;
        } catch (Win32Exception e) {
            if (args.Length == 0) Console.WriteLine(e.NativeErrorCode == 1223 ? "ERR UAC_CANCELLED" : "ERR UAC_FAILED");
        } catch {
            if (args.Length == 0) Console.WriteLine("ERR HIGH_CONTROLLER_FAILED");
        }
        return 1;
    }
}
