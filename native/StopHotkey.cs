using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class StopHotkey {
    delegate IntPtr KeyFilter(int code,IntPtr message,IntPtr data);
    [DllImport("user32.dll",SetLastError=true)]
    static extern IntPtr SetWindowsHookExW(int id,KeyFilter filter,IntPtr module,uint thread);
    [DllImport("user32.dll")]static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr message,IntPtr data);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll")]static extern bool RegisterHotKey(IntPtr hwnd,int id,int flags,int key);
    [DllImport("user32.dll")]static extern bool UnregisterHotKey(IntPtr hwnd,int id);

    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    static readonly AutoResetEvent Signal=new AutoResetEvent(false);
    static readonly KeyFilter Callback=Filter;
    static StopChord chord;
    static IntPtr Filter(int code,IntPtr message,IntPtr data) {
        if(code==0) {
            bool stop;
            bool consume=chord.Handle(Marshal.ReadInt32(data),Marshal.ReadInt32(data,8),out stop);
            // No I/O, timers or waiting in the low-level callback.
            if(stop)Signal.Set();
            if(consume)return new IntPtr(1);
        }
        return CallNextHookEx(IntPtr.Zero,code,message,data);
    }
    // One instance per process. The normal helper and the approved host use
    // the same filter. Neither the hook nor its notification thread owns the host.
    internal static string Run(string[] args,Action<string> send,CancellationToken stop) {
        int key,mods;
        if(args.Length!=3 || !int.TryParse(args[0],out key) || !int.TryParse(args[1],out mods)
           || mods<0 || mods>15 || (args[2]!="0" && args[2]!="1"))return "UNAVAILABLE";
        bool functionKey=key>=112 && key<=135 && key!=123;
        bool ordinary=key==19 || key==27 || (key>=48 && key<=57) || (key>=65 && key<=90);
        if(!functionKey && !(ordinary && mods!=0))return "UNAVAILABLE";
        bool consume=args[2]=="1",created;
        // A held trigger during handover must be released before it can fire.
        chord=new StopChord(key,mods,consume,GetAsyncKeyState(key)<0);
        using(var claim=new Mutex(false,consume?"Local\\TCM-Stop-"+mods+"-"+key:null,out created)) {
            // Only probe registration. Keeping it would swallow injected shortcuts.
            if(consume) {
                if(!created || !RegisterHotKey(IntPtr.Zero,1,mods,key))return "CONFLICT";
                UnregisterHotKey(IntPtr.Zero,1);
            }
            if(stop.IsCancellationRequested)return "EXITED";
            IntPtr hook=SetWindowsHookExW(13,Callback,GetModuleHandle(null),0);
            if(hook==IntPtr.Zero)return "UNAVAILABLE";
            using(var end=CancellationTokenSource.CreateLinkedTokenSource(stop))
            using(var timer=new System.Windows.Forms.Timer{Interval=100}) {
                var notify=new Thread(() => {
                    try {
                        var waits=new WaitHandle[]{end.Token.WaitHandle,Signal};
                        while(WaitHandle.WaitAny(waits)==1)send("STOP");
                    } catch(IOException){end.Cancel();}
                      catch(ObjectDisposedException){}
                }){IsBackground=true};
                try {
                    timer.Tick+=(sender,e)=>{if(end.IsCancellationRequested)Application.ExitThread();};
                    timer.Start();
                    send("READY");
                    notify.Start();
                    Application.Run();
                } finally {
                    UnhookWindowsHookEx(hook);
                    end.Cancel();
                    if(notify.IsAlive)notify.Join(500);
                }
            }
            return "EXITED";
        }
    }
    [STAThread]
    static void Main(string[] args) {
        var output=new StreamWriter(Console.OpenStandardOutput()){AutoFlush=true};
        var end=new CancellationTokenSource();
        new Thread(delegate(){
            try {Console.ReadLine();} catch(IOException) {}
            finally {end.Cancel();}
        }){IsBackground=true}.Start();
        try {output.WriteLine(Run(args,output.WriteLine,end.Token));}
        catch(IOException){}
    }
}
