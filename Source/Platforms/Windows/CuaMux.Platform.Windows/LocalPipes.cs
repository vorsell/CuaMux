using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using CuaMux.Contracts;

using CuaMux.Transport;

namespace CuaMux.Platform.Windows;

// Ordinary links use CurrentUserOnly at both ends. Only the elevated broker connects across levels.
// The manager supplies the actual Process.Id, never an ID from an RPC.
public sealed class LocalPipes : IChildListener
{
    private const PipeOptions Options = PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous;
    public string Name { get; } = "CuaMux-" + Protocol.NewId();
    private readonly NamedPipeServerStream data;
    private readonly NamedPipeServerStream control;

    private readonly NamedPipeServerStream? signals;

    public LocalPipes(bool withSignals=false)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        data = Server(Name + "-Data");
        try
        {
            control = Server(Name + "-Control");
            if(withSignals) signals=Server(Name+"-Signals");
        }
        catch { Dispose(); throw; }
    }

    private static NamedPipeServerStream Server(string name) => new(name, PipeDirection.InOut, 1,
        PipeTransmissionMode.Byte, Options | PipeOptions.FirstPipeInstance, 16384, 16384);

    public async Task<ChannelPair> AcceptAsync(int childPid, CancellationToken token)
    {
        try
        {
            await data.WaitForConnectionAsync(token);
            await control.WaitForConnectionAsync(token);
            Protocol.Require(GetNamedPipeClientProcessId(data.SafePipeHandle, out var first) && first == childPid &&
                GetNamedPipeClientProcessId(control.SafePipeHandle, out var second) && second == childPid, "WRONG_PEER");
            if(signals!=null)
            {
                await signals.WaitForConnectionAsync(token);
                Protocol.Require(GetNamedPipeClientProcessId(signals.SafePipeHandle,out var third) && third==childPid,"WRONG_PEER");
            }
            return new(data,control,signals);
        }
        catch { Dispose(); throw; }
    }

    public static Task<ChannelPair> ConnectAsync(string name,int parentPid,CancellationToken token)
        => ConnectCore(name,parentPid,Options,token);

    public static async Task<ChannelPair> ConnectToManagerAsync(string name,System.Diagnostics.Process manager,
        string expectedImage,CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        Protocol.Require(CurrentPrivilege()==Privilege.Elevated && !manager.HasExited &&
            manager.SessionId==System.Diagnostics.Process.GetCurrentProcess().SessionId &&
            string.Equals(manager.MainModule?.FileName,expectedImage,StringComparison.OrdinalIgnoreCase) &&
            name.StartsWith("CuaMux-",StringComparison.Ordinal) && name.Length==39, "WRONG_PEER");
        Protocol.Require(OpenProcessToken(manager.SafeHandle,8,out var handle),"WRONG_PEER");
        using(handle)
        using(var self=WindowsIdentity.GetCurrent())
        using(var other=new WindowsIdentity(handle.DangerousGetHandle()))
            Protocol.Require(self.User!=null && self.User==other.User &&
                GetTokenInformation(handle,20,out int high,4,out _) && high==0,"WRONG_PEER");
        // Keep the normal server's original DACL. Client CurrentUserOnly also demands equal elevation.
        // Identification prevents the server from impersonating this elevated process.
        var pair=await ConnectCore(name,manager.Id,PipeOptions.Asynchronous,token,true);
        if(!manager.HasExited) return pair;
        pair.Dispose();
        throw new ProtocolException("WRONG_PEER");
    }

    [DllImport("advapi32.dll")]
    private static extern bool OpenProcessToken(SafeProcessHandle process,int access,out SafeAccessTokenHandle token);

    private static async Task<ChannelPair> ConnectCore(string name,int parentPid,PipeOptions options,CancellationToken token,bool withSignals=false)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        Protocol.CheckId(name);
        NamedPipeClientStream Open(string suffix) => new(".", name + suffix, PipeDirection.InOut, options,
            TokenImpersonationLevel.Identification);

        var first = Open("-Data");
        NamedPipeClientStream? second = null, signals=null;
        try
        {
            second = Open("-Control");
            await first.ConnectAsync(token);
            await second.ConnectAsync(token);
            Protocol.Require(GetNamedPipeServerProcessId(first.SafePipeHandle, out var pid) && pid == parentPid &&
                GetNamedPipeServerProcessId(second.SafePipeHandle, out var other) && other == parentPid, "WRONG_PEER");
            if(withSignals)
            {
                signals=Open("-Signals");
                await signals.ConnectAsync(token);
                Protocol.Require(GetNamedPipeServerProcessId(signals.SafePipeHandle,out var third) && third==parentPid,"WRONG_PEER");
            }
            return new(first,second,signals);
        }
        catch { first.Dispose(); second?.Dispose(); signals?.Dispose(); throw; }
    }

    public static Privilege CurrentPrivilege()
    {
        if (!OperatingSystem.IsWindows()) return Privilege.Unknown;
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
        return GetTokenInformation(identity.AccessToken, 20 /* TokenElevation */, out int elevated, 4, out _)
            ? (elevated != 0 ? Privilege.Elevated : Privilege.Standard)
            : throw new ProtocolException("PRIVILEGE_UNKNOWN");
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int id);
    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int id);
    [DllImport("advapi32.dll")]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int infoClass,
        out int value, int size, out int written);

    public void Dispose() { data.Dispose(); control?.Dispose(); signals?.Dispose(); }
}
