// Loaded only by Test-Panel.ps1 -CheckSounds. Reads scalar peaks on the default
// render endpoint's shared System Sounds session. No samples or microphone access.
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

public sealed class PanelSoundMeter : IDisposable
{
    [ComImport,Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class Devices {}
    [ComImport,Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevices
    {
        void SkipEnumerate();
        void GetDefaultAudioEndpoint(int flow,int role,out IDevice endpoint);
    }
    [ComImport,Guid("D666063F-1587-4E43-81F1-B948E807363F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevice
    {
        void Activate(ref Guid id,int context,IntPtr options,[MarshalAs(UnmanagedType.IUnknown)] out object obj);
    }
    [ComImport,Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISessions
    {
        void SkipControl(); void SkipVolume();
        void GetSessionEnumerator(out IEntries entries);
    }
    [ComImport,Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEntries
    {
        void GetCount(out int count);
        void GetSession(int index,[MarshalAs(UnmanagedType.IUnknown)] out object session);
    }
    [ComImport,Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IControl2
    {
        void SkipState(); void SkipName(); void SkipSetName(); void SkipIcon(); void SkipSetIcon();
        void SkipGroup(); void SkipSetGroup(); void SkipRegister(); void SkipUnregister();
        void SkipSessionId(); void SkipInstanceId(); void SkipPid();
        [PreserveSig] int IsSystemSoundsSession();
    }
    [ComImport,Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMeter { void GetPeakValue(out float peak); }

    [DllImport("shell32.dll",ExactSpelling=true)]
    static extern int SHQueryUserNotificationState(out int state);
    public static int ShellState()=>SHQueryUserNotificationState(out int state)==0?state:-1;

    static IMeter Open()
    {
        var devices=(IDevices)new Devices();
        devices.GetDefaultAudioEndpoint(0,0,out var endpoint);
        var id=typeof(ISessions).GUID;
        endpoint.Activate(ref id,23,IntPtr.Zero,out var manager);
        ((ISessions)manager).GetSessionEnumerator(out var entries);
        entries.GetCount(out int count);
        for(int i=0;i<count;i++)
        {
            entries.GetSession(i,out var session);
            if(((IControl2)session).IsSystemSoundsSession()==0) return (IMeter)session;
        }
        throw new InvalidOperationException("No System Sounds session on default render endpoint");
    }

    readonly CancellationTokenSource stop=new CancellationTokenSource(TimeSpan.FromSeconds(25));
    readonly Task worker;
    public float Peak { get; private set; }
    public int Readings { get; private set; }
    public int Active { get; private set; }
    public long SpanMs { get; private set; }
    public PanelSoundMeter()
    {
        var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        worker=Task.Run(() => {
            try
            {
                var meter=Open();
                long first=-1;
                do
                {
                    meter.GetPeakValue(out float level);
                    Readings++;
                    Peak=Math.Max(Peak,level);
                    if(level>0.00005f)
                    {
                        long now=Environment.TickCount64;
                        if(first<0)first=now;
                        SpanMs=now-first;
                        Active++;
                    }
                    ready.TrySetResult(true);
                } while(!stop.Token.WaitHandle.WaitOne(9));
            }
            catch(Exception e) { if(!ready.TrySetException(e))throw; }
        });
        ready.Task.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
    }
    public void Dispose()
    {
        stop.Cancel();
        worker.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
        stop.Dispose();
    }
}
