using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using CuaMux.Contracts;
using CuaMux.Manager;
using CuaMux.Transport;

namespace CuaMux.Client;

internal static class Endpoint
{
    public static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
    public static readonly string Config = Path.Combine(Root, "Config", "Manager.local.json");
    public static readonly string Mock = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../CuaMux.MockExecutor",
        new DirectoryInfo(AppContext.BaseDirectory).Name, "CuaMux.MockExecutor.exe"));
    public static readonly string Desktop = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../CuaMux.Executor",
        new DirectoryInfo(AppContext.BaseDirectory).Name, "CuaMux.Executor.exe"));
    private static readonly int Session = Process.GetCurrentProcess().SessionId;
    private static readonly string Image = Path.Combine(AppContext.BaseDirectory, "CuaMux.Client.exe");
    internal static readonly string Name = MakeName();
    private static string MakeName()
    {
        using var id = WindowsIdentity.GetCurrent();
        var key = $"{id.User!.Value}/{Session}/{Image.ToUpperInvariant()}";
        return "CuaMux-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32];
    }

    public static void CheckHost()
    {
        Protocol.Require(string.Equals(Environment.ProcessPath, Image, StringComparison.OrdinalIgnoreCase), "USE_APPHOST");
        Protocol.Require(LocalPipes.CurrentPrivilege() == Privilege.Standard, "STANDARD_PROCESS_REQUIRED");
    }

    public static void CheckPeer(PipeStream stream)
    {
        int pid;
        bool found = stream is NamedPipeServerStream
            ? GetNamedPipeClientProcessId(stream.SafePipeHandle, out pid)
            : GetNamedPipeServerProcessId(stream.SafePipeHandle, out pid);
        Protocol.Require(found && pid > 0, "WRONG_PEER");
        using var other = Process.GetProcessById(pid);
        Protocol.Require(other.SessionId == Session && !other.HasExited &&
            string.Equals(other.MainModule?.FileName, Image, StringComparison.OrdinalIgnoreCase), "WRONG_PEER");
    }

    private static NamedPipeClientStream? TryOpen(int timeout)
    {
        var pipe = new NamedPipeClientStream(".", Name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
        try
        {
            pipe.Connect(timeout);
            CheckPeer(pipe);
            return pipe;
        }
        catch (TimeoutException) { pipe.Dispose(); return null; }
        catch { pipe.Dispose(); throw; }
    }

    // Keep the OS mutex on one thread. Both contention and startup consume the original deadline.
    public static NamedPipeClientStream? Connect(bool launch, Deadline budget)
    {
        var pipe = TryOpen(Math.Min(100, budget.RemainingMs));
        if (pipe != null || !launch) return pipe;
        // Only load startup options on a cold start. A draft on disk must not
        // affect an already running Manager, even during a manual file edit.
        int limit=Settings.Load(Config).StartupSeconds*1000;
        int remaining=Math.Min(budget.RemainingMs,limit);
        Protocol.Require(remaining>0,"START_TIMEOUT");
        return Start(new Deadline(remaining));
    }

    public static void Restart(Server previous, int startupSeconds)
    {
        // Reuse the ordinary startup gate. Never replay a caller command, credential or UAC request.
        Start(new Deadline(startupSeconds * 1000), previous);
    }

    private static NamedPipeClientStream? Start(Deadline budget, Server? previous = null)
    {
        using var mutex = new Mutex(false, @"Local\" + Name + "-Start");
        try { Protocol.Require(mutex.WaitOne(budget.RemainingMs), "START_TIMEOUT"); }
        catch (AbandonedMutexException) { }
        try
        {
            NamedPipeClientStream? pipe;
            if (previous == null)
            {
                pipe = TryOpen(Math.Min(50, budget.RemainingMs));
                if (pipe != null) return pipe;
            }
            else previous.Dispose();
            Protocol.Require(budget.RemainingMs > 0, "START_TIMEOUT");
            // Process.Start enables handle inheritance when redirecting streams. A pipe inherited
            // from PowerShell would otherwise keep the launcher's stdout open until Manager exits.
            foreach (int which in new[] { -10, -11, -12 })
            {
                var handle = GetStdHandle(which);
                if (handle != 0 && handle != -1)
                    Protocol.Require(SetHandleInformation(handle, 1 /* HANDLE_FLAG_INHERIT */, 0), "HANDLE_ISOLATION");
            }
            using var manager = Process.Start(new ProcessStartInfo(Image, previous==null ? "--serve" : previous.ReopenPanel ? "--serve-window" : "--serve-replacement")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            }) ?? throw new ProtocolException("START_FAILED");
            manager.StandardInput.Close();
            if (previous != null)
            {
                // A throwaway probe can disconnect before the new server even enters its first
                // accept. A private startup receipt needs no client connection or credential.
                string? ready = manager.StandardOutput.ReadLineAsync()
                    .WaitAsync(TimeSpan.FromMilliseconds(budget.RemainingMs)).GetAwaiter().GetResult();
                Protocol.Require(ready == "READY" && !manager.HasExited, "START_FAILED");
                return null;
            }
            while (budget.RemainingMs > 0)
            {
                pipe = TryOpen(Math.Min(125, budget.RemainingMs));
                if (pipe != null) return pipe;
                if (manager.HasExited) throw new ProtocolException("START_FAILED");
            }
            throw new ProtocolException("START_TIMEOUT");
        }
        finally { mutex.ReleaseMutex(); }
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int which);
    [DllImport("kernel32.dll")]
    private static extern bool SetHandleInformation(nint handle, uint mask, uint flags);
    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int id);
    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int id);
}
