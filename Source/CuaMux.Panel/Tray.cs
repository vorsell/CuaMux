using System.Runtime.InteropServices;
using CuaMux.Contracts;

namespace CuaMux.Panel;

// A top-level hidden owner can receive TaskbarCreated broadcasts even when the form is hidden.
// Native NIF_INFO supports silent delivery and explicit dismissal using an empty body.
internal sealed class Tray : NativeWindow, IDisposable
{
    private const int Callback=0x8000+181;
    private readonly int recreated=RegisterWindowMessageW("TaskbarCreated");
    private readonly Action open;
    private readonly Action<long> clicked;
    private readonly Action changed;
    private readonly System.Windows.Forms.Timer retry=new(){Interval=1500};
    private int attempts;
    private long last;
    private bool desired;
    private TrayVisual visual;
    private Icon? image;
    private int pixels;
    private (long Serial,string Body,Action<long> Delivered)? pending;
    public bool Ready { get; private set; }
    public ContextMenuStrip? Menu { get; set; }

    public Tray(Action open,Action<long> clicked,Action changed)
    {
        this.open=open;
        this.clicked=clicked;
        this.changed=changed;
        CreateHandle(new CreateParams{Caption="CuaMux.Tray",ExStyle=0x80});
        retry.Tick+=(_,_)=>{retry.Stop(); Install();};
    }
    private IconData Data()=>new()
    {
        Size=Marshal.SizeOf<IconData>(),Window=Handle,Id=1,Flags=7,CallbackMessage=Callback,
        Icon=image!.Handle,Tip=visual.Tip,Info="",Title=""
    };
    private void Install()
    {
        if(!desired || Ready) return;
        var icon=Data();
        Ready=Shell_NotifyIconW(0,ref icon) || Shell_NotifyIconW(1,ref icon);
        if(!Ready && ++attempts<5) retry.Start();
        if(Ready) ShowPending();
        changed();
    }
    private void RefreshIcon(TrayVisual next,bool rescale=false)
    {
        int size=image==null || rescale ? GetSystemMetricsForDpi(49,GetDpiForSystem()) : pixels;
        bool replace=image==null || pixels!=size || next.Status!=visual.Status || next.Badge!=visual.Badge;
        if(!replace && next.Tip==visual.Tip) return;
        if(replace)
        {
            var previous=image;
            image=TrayVisual.Load(next.Status,next.Badge,size);
            pixels=size;
            previous?.Dispose();
        }
        visual=next;
        if(!Ready) return;
        var data=Data();
        data.Flags=replace?6:4; // NIF_ICON | NIF_TIP or NIF_TIP alone
        if(!Shell_NotifyIconW(1,ref data))
        {
            Ready=false;
            attempts=0;
            Install();
        }
    }
    public void Apply(PanelState state,Func<string,string> tr,Action<long> delivered)
    {
        pending=state.Notice is {} n && n.Serial!=last
            ? (n.Serial,string.Format(tr("notice"),n.Count),delivered) : null;
        if(state.Mode==GuiMode.Off && state.Notice==null)
        {
            if(desired) {desired=false;Remove();}
            return;
        }
        RefreshIcon(TrayVisual.From(state.View,tr));
        if(!desired) {desired=true;attempts=0;Install();}
        if(state.Notice==null)
        {
            if(last!=0 && Ready) Balloon("");
            last=0;
        }
        else ShowPending();
    }
    private void ShowPending()
    {
        if(!Ready || pending is not {} notice) return;
        pending=null;
        if(!Balloon(notice.Body)) return;
        last=notice.Serial;
        notice.Delivered(last);
    }
    // NIIF_INFO | NIIF_RESPECT_QUIET_TIME | NIIF_NOSOUND. The host owns all audio.
    internal const int BalloonFlags=1|0x80|0x10;
    private bool Balloon(string body)
    {
        var data=Data();
        data.Flags=0x10;
        data.Title=body.Length==0?"":"CuaMux";
        data.Info=body;
        data.InfoFlags=BalloonFlags;
        return Shell_NotifyIconW(1,ref data);
    }
    protected override void WndProc(ref Message m)
    {
        if(m.Msg==recreated && desired)
        {
            Ready=false;
            attempts=0;
            RefreshIcon(visual,true);
            Install();
        }
        // WM_SETTINGCHANGE, WM_DISPLAYCHANGE and WM_DPICHANGED on our hidden top-level window.
        if(desired && m.Msg is 0x1a or 0x7e or 0x2e0) RefreshIcon(visual,true);
        if(m.Msg==Callback)
        {
            switch((int)m.LParam & 65535)
            {
                case 0x203:case 0x401:open();break;
                case 0x205:
                    SetForegroundWindow(Handle);
                    Menu?.Show(Cursor.Position);
                    break;
                case 0x405: if(last!=0) clicked(last);break;
            }
        }
        base.WndProc(ref m);
    }
    private void Remove()
    {
        retry.Stop();
        if(Ready)
        {
            if(last!=0) Balloon("");
            var data=Data();
            Shell_NotifyIconW(2,ref data);
        }
        Ready=false;
        last=0;
        pending=null;
        image?.Dispose();
        image=null;
    }
    public void Dispose()
    {
        desired=false; Remove();retry.Dispose();Menu?.Dispose();DestroyHandle();
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct IconData
    {
        public int Size;
        public nint Window;
        public int Id,Flags,CallbackMessage;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Tip;
        public int State,StateMask;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Info;
        public int Timeout;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] public string Title;
        public int InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }
    [DllImport("shell32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(int message,ref IconData data);
    [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    private static extern int RegisterWindowMessageW(string value);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index,uint dpi);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
}
