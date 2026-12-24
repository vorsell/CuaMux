using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace CuaMux.PanelTests.Ime;

// Observe only controls created by this probe. No input text, key codes or global hooks.
internal sealed class InputTrace : IDisposable
{
    [DllImport("user32.dll")] private static extern nint GetFocus();
    [DllImport("user32.dll")] private static extern nint GetKeyboardLayout(uint thread);
    [DllImport("imm32.dll")] private static extern nint ImmGetContext(nint window);
    [DllImport("imm32.dll")] private static extern bool ImmReleaseContext(nint window,nint context);
    [DllImport("imm32.dll")] private static extern bool ImmGetOpenStatus(nint context);
    [DllImport("imm32.dll")] private static extern bool ImmGetConversionStatus(nint context,out uint conversion,out uint sentence);

    internal readonly record struct Mode(string Open,string Conversion)
    {
        public override string ToString()=>Conversion=="—"?Open:$"{Open} / {Conversion}";
    }
    internal readonly record struct State(string Focus,string Layout,Mode Ime);
    internal sealed record Entry(long Ms,string Event,string Target,State Current,Mode? TargetIme);
    private readonly int uiThread=Environment.CurrentManagedThreadId;
    private readonly Stopwatch clock=Stopwatch.StartNew();
    private readonly Dictionary<nint,string> names=[];
    private readonly Queue<Entry> queued=[];
    private readonly StreamWriter file;
    private bool reading,closed;
    private State? last;
    private static readonly JsonSerializerOptions Json=new(){Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    internal readonly string Folder;
    internal State Current=>last??default;

    internal InputTrace(bool automatic)
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..",".."));
        Folder=Path.Combine(root,"DesktopTests","Ime",
            $"{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}-{(automatic?"Auto":"Manual")}");
        Directory.CreateDirectory(Folder);
        file=new(Path.Combine(Folder,"Events.jsonl"),false,new UTF8Encoding(false));
    }

    internal void Watch(Control control,string id)
    {
        nint handle=0;
        Listener? hook=null;
        void Attach()
        {
            handle=control.Handle;
            names[handle]=id;
            hook=new Listener(this,handle,id);
        }
        control.HandleCreated+=(_,_)=>Attach();
        control.HandleDestroyed+=(_,_)=>
        {
            names.Remove(handle);
            if(hook?.Handle!=0) hook?.ReleaseHandle();
            hook=null;
        };
        if(control.IsHandleCreated) Attach();
        if(control is Button) control.Click+=(_,_)=>
        {
            if(Environment.CurrentManagedThreadId==uiThread) Mark("Click",id);
            else control.BeginInvoke(()=>Mark("Click",id));
        };
    }

    private static Mode Read(nint window)
    {
        if(window==0) return new("—","—");
        nint context=ImmGetContext(window);
        if(context==0) return new("无上下文","—");
        try
        {
            string open=ImmGetOpenStatus(context)?"开":"关";
            if(!ImmGetConversionStatus(context,out uint mode,out _)) return new(open,"—");
            return new(open,$"{((mode&1)!=0?"本地":"字母")} 0x{mode:X}");
        }
        finally {ImmReleaseContext(window,context);}
    }

    internal void Mark(string? action=null,string target="",nint sender=0)
    {
        if(reading || closed) return;
        reading=true;
        try
        {
            nint focus=GetFocus();
            string layout=unchecked((uint)GetKeyboardLayout(0)).ToString("X8");
            bool known=names.TryGetValue(focus,out string? name);
            State state=new(name??(focus==0?"无":"其他控件"),layout,Read(known?focus:0));
            if(action==null && last==state) return;
            last=state;
            Mode? other=focus!=sender && names.ContainsKey(sender)?Read(sender):null;
            queued.Enqueue(new(clock.ElapsedMilliseconds,action??"状态变化",target,state,other));
        }
        finally {reading=false;}
    }

    // Don't touch the UI or disk from a window procedure.
    internal void Drain(Action<Entry>? display=null)
    {
        if(queued.Count==0) return;
        while(queued.TryDequeue(out var item))
        {
            file.WriteLine(JsonSerializer.Serialize(item,Json));
            display?.Invoke(item);
        }
        file.Flush();
    }

    public void Dispose()
    {
        if(closed) return;
        closed=true;
        Drain();
        file.Dispose();
    }

    private sealed class Listener : NativeWindow
    {
        private readonly InputTrace log;
        private readonly string id;
        internal Listener(InputTrace owner,nint window,string name)
        {
            log=owner;id=name;
            AssignHandle(window);
        }
        protected override void WndProc(ref Message m)
        {
            string? label=m.Msg switch
            {
                0x0007=>"获得焦点",0x0008=>"失去焦点",
                0x0050=>"请求切换布局",0x0051=>"切换布局",
                0x0201=>"按下",0x0202=>"松开",
                0x0281=>m.WParam!=0?"激活上下文":"停用上下文",
                0x0282 when m.WParam==6=>"转换模式通知",
                0x0282 when m.WParam==8=>"开关通知",
                _=>null
            };
            nint window=m.HWnd;
            if(label!=null) log.Mark(label,id,window);
            base.WndProc(ref m);
            if(label!=null) log.Mark(label+"后",id,window);
        }
    }
}
