using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using CuaMux.Contracts;
using CuaMux.Manager;
using CuaMux.Platform.Linux;
using CuaMux.Transport;

[assembly: SupportedOSPlatform("linux")]

namespace CuaMux.Client;

internal static class Endpoint
{
    public static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
    public static readonly string Config = Path.Combine(Root, "Config", "Manager.local.json");
    public static readonly string Mock = LinuxPeer.Sibling("CuaMux.MockExecutor");
    public static readonly string Panel = LinuxPeer.Sibling("CuaMux.Panel");
    public static readonly string Image = Path.Combine(AppContext.BaseDirectory, "CuaMux.Client");
    private static readonly string Key = $"{LinuxPeer.User}/{LinuxPeer.Login(Environment.ProcessId)}/{Image}";
    public static readonly string Name = "CuaMux-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Key)))[..32];
    // Abstract sockets have no stale pathname after a crash. The name is never an identity.
    public static readonly UnixDomainSocketEndPoint Address = new("\0" + Name);

    public static void CheckHost()
    {
        LinuxPeer.RequireStandardUser();
        Protocol.Require(Environment.ProcessPath == Image, "USE_APPHOST");
    }

    public static readonly string Desktop = LinuxPeer.Sibling("CuaMux.Executor.Linux");
    internal static void ValidateSettings(Settings settings)
    {
        if(settings.Desktop.Library==null) return;
        Protocol.Require(Environment.GetEnvironmentVariable("CUAMUX_X11_LAB")=="1", "LINUX_DESKTOP_UNSUPPORTED");
        X11Desktop.RequireLab();
        X11Desktop.ValidateStop(settings.EmergencyStop);
        Protocol.Require(File.Exists(Desktop),"EXECUTOR_MISSING");
        Protocol.Require(File.Exists(settings.Desktop.Library),"DRIVER_MISSING");
    }

    internal static void Validate(Settings settings)
    {
        ValidateSettings(settings);
        Protocol.Require(Directory.Exists($"/run/user/{LinuxPeer.User}"), "LOGIN_REQUIRED");
        if(settings.Desktop.Library==null) Protocol.Require(File.Exists(Mock), "MOCK_MISSING");
    }

    private static NetworkStream? TryOpen(Deadline budget)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            using var timeout = new CancellationTokenSource(budget.RemainingMs);
            socket.ConnectAsync(Address, timeout.Token).AsTask().GetAwaiter().GetResult();
            LinuxPeer.Check(socket, Image);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionRefused)
        { socket.Dispose(); return null; }
        catch { socket.Dispose(); throw; }
    }

    public static NetworkStream? Connect(bool launch, Deadline budget)
    {
        var pipe = TryOpen(budget);
        if (pipe != null || !launch) return pipe;
        var settings = Settings.Load(Config);
        Validate(settings);
        int remaining = Math.Min(budget.RemainingMs, settings.StartupSeconds * 1000);
        Protocol.Require(remaining > 0, "START_TIMEOUT");
        return Start(new Deadline(remaining), null);
    }

    public static void Restart(Server previous, int startupSeconds)
        => Start(new Deadline(startupSeconds * 1000), previous);

    private static NetworkStream? Start(Deadline budget, Server? previous)
    {
        // Serialize competing launches and restart without PID files or a TCP listener.
        using var gate = StartupGate(budget);
        if (previous == null)
        {
            var active = TryOpen(budget);
            if (active != null) return active;
        }
        else previous.Dispose();
        string mode = previous == null ? "--serve" : previous.ReopenPanel ? "--serve-window" : "--serve-replacement";
        using var manager = Process.Start(new ProcessStartInfo(Image, mode)
        {
            UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        }) ?? throw new ProtocolException("START_FAILED");
        manager.StandardInput.Close();
        string? ready = manager.StandardOutput.ReadLineAsync()
            .WaitAsync(TimeSpan.FromMilliseconds(budget.RemainingMs)).GetAwaiter().GetResult();
        Protocol.Require(ready == "READY" && !manager.HasExited, "START_FAILED");
        return previous == null ? TryOpen(budget) ?? throw new ProtocolException("START_FAILED") : null;
    }

    private static Socket StartupGate(Deadline budget)
    {
        while (budget.RemainingMs > 0)
        {
            try { return LinuxPeer.Listen(new("\0" + Name + "-Start"), 1); }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.AddressAlreadyInUse)
            { Thread.Sleep(Math.Min(30, budget.RemainingMs)); }
        }
        throw new ProtocolException("START_TIMEOUT");
    }
}
