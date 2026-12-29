using System.Diagnostics;
using System.Runtime.InteropServices;
using CuaMux.Contracts;
using CuaMux.Driver;
using CuaMux.Platform.Windows;

namespace CuaMux.ExecutorTests;

// Private fixture only. F8 and button holds use targeted messages. The separate
// foreground driver trial requires an explicit start click and hit checks.
// No native handle, key or message can be supplied through a client request.
internal sealed class WindowsTrialAdapter : IDisposable
{
    [DllImport("user32.dll",EntryPoint="PostMessageW")]
    private static extern bool Post(nint hwnd,uint message,nint key,nint data);

    private readonly InputProbe target;
    private readonly nint original;
    private readonly PointerLayer layer=new();
    private readonly System.Windows.Forms.Timer watch=new() { Interval=80 };
    private Point localTip;
    private ActionKind? held;
    private bool enabled=true;
    private bool disposed;

    internal WindowsTrialAdapter(InputProbe target)
    {
        this.target=target;
        original=target.Handle;
        watch.Tick+=RefreshMarker;
        target.LocationChanged+=RefreshMarker;
        target.Resize+=RefreshMarker;
        target.HandleDestroyed+=ForgetMarker;
    }

    // The optional 0.87 fields are deliberately limited to the experimental adapter.
    // Start with the same conversion and target identity as normal client coordinates.
    internal static ToolCall MapTrial(Target target,Bounds area,bool front,string which)
    {
        ClientStep step=which switch
        {
            "line" or "page"=>new(ActionKind.Scroll,Foreground:front,Space:"client",X:110,Y:245,
                Direction:"down",Amount:1),
            "ctrl-drag"=>new(ActionKind.Drag,Foreground:front,Space:"client",X:110,Y:245,
                ToX:340,ToY:245,DurationMs:550),
            _=>throw new ProtocolException("UNSUPPORTED")
        };
        step.Validate();
        var call=Actions.Map(target,step,null,null,area);
        if(which=="ctrl-drag") call.Args.Add("modifier",new[]{"ctrl"});
        else call.Args.Add("by",which);
        return call;
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    private static bool Clear()=>!new[]{1,2,4,16,17,18,91,92}.Any(k=>GetAsyncKeyState(k)<0);

    internal static async Task<int> MeasureAsync(IDriver driver,Process fixture,nint hwnd,bool front,
        Func<string,int> read,CancellationToken token)
    {
        using var system=new WindowsDesktopTools();
        var place=system.Inspect(hwnd,fixture.Id,"Counter","fixture")??throw new InvalidOperationException("Missing window");
        if(place.Info.Privilege!=Privilege.Standard || place.Info.Client is not {} client)
            throw new InvalidOperationException("Not a standard client");
        var area=system.InputArea(hwnd,place.Info.Bounds);
        int line=0,page=0;
        foreach(string which in new[]{"line","page","ctrl-drag"})
        {
            var call=MapTrial(place,area,front,which);
            int wheel=read("wheel"),delta=read("wheelDelta"),down=read("press"),up=read("release");
            int moves=read("move"),ctrlMoves=read("ctrlMoves"),flag=read("CtrlFlag"),ctrl=read("CtrlKey");
            var current=system.Inspect(hwnd,fixture.Id,"Counter","fixture");
            if(fixture.HasExited || current?.Key!=place.Key || !Actions.SameView(place.Info,current.Info) ||
                current.Info.Focused!=front || !WindowsDesktop.Instance.InputAccessible() || !Clear() ||
                system.InputArea(hwnd,current.Info.Bounds)!=area)
                throw new InvalidOperationException("Fixture focus, geometry, keys or desktop changed");
            if(front)
                for(int x=110;x<=340;x+=10)
                    if(!CuaMux.Driver.Windows.Hit(hwnd,new(place.Info.Bounds.X+client.X+x,place.Info.Bounds.Y+client.Y+245)))
                        throw new InvalidOperationException("Fixture covered");
            string delivery="returned";
            try { await driver.InvokeAsync(call.Name,call.Args,token); }
            catch(DriverError e) {delivery=e.Failure.ToString();}
            await Task.Delay(350,token);
            int dw=read("wheel")-wheel,dd=read("wheelDelta")-delta;
            int presses=read("press")-down,releases=read("release")-up;
            int held=read("ctrlMoves")-ctrlMoves,steps=read("move")-moves;
            bool sameFocus=CuaMux.Driver.Windows.Focused(hwnd)==front;
            Console.WriteLine($"{which} front={front} {delivery} wheel={dw} delta={dd} down/up={presses}/{releases} "+
                $"ctrlFlag={read("CtrlFlag")-flag} ctrlKey={read("CtrlKey")-ctrl} heldMoves={held}/{steps} focusKept={sameFocus} clear={Clear()}");
            if(!sameFocus || !Clear() || presses!=releases || fixture.HasExited)
                throw new InvalidOperationException("Stop: focus, button or modifier state changed");
            if(!front)
            {
                // 0.87.0 baseline. Flag changed support or a side effect on rejection.
                if(delivery!=nameof(Failure.BackgroundUnavailable) || dw!=0 || dd!=0 || presses!=0 ||
                   steps!=0 || read("CtrlFlag")!=flag || read("CtrlKey")!=ctrl) return 1;
                continue;
            }
            if(delivery!="returned") return 1;
            if(which=="ctrl-drag")
            {
                if(dw!=0 || presses!=1 || held<1 || held!=steps || read("CtrlFlag")!=flag+1 || read("CtrlKey")!=ctrl+1)
                    return 1;
            }
            else
            {
                if(presses!=0 || dw<1) return 1;
                if(which=="line") line=dd; else page=dd;
            }
        }
        if(front && (line>=0 || page>=line)) return 1;
        return 0;
    }

    internal bool MarkerVisible=>!layer.IsDisposed && layer.Visible;

    public bool Enabled
    {
        get=>enabled;
        set { enabled=value; if(!value) HideMarker(); }
    }

    public bool Aim(Point local)
    {
        if(!CanShow(local))
        {
            HideMarker();
            return false;
        }
        localTip=local;
        layer.Location=target.PointToScreen(local);
        if(!layer.Visible) layer.Show(target);
        if(layer.Visible) watch.Start();
        return layer.Visible;
    }

    private bool CanShow(Point point)=>enabled && Alive() && target.Visible &&
        target.WindowState!=FormWindowState.Minimized &&
        target.ClientRectangle.Contains(new Rectangle(point,layer.Size)) &&
        WindowsDesktop.Instance.InputAccessible() && target.Uncovered(point,layer.Size);

    // A different window can cover this one without changing its geometry.
    // Watch only while shown. A hidden marker needs a new explicit aim.
    private void RefreshMarker(object? sender,EventArgs e)
    {
        if(disposed || !watch.Enabled) return;
        if(!MarkerVisible || !CanShow(localTip)) { HideMarker(); return; }
        Point next=target.PointToScreen(localTip);
        if(layer.Location!=next) layer.Location=next;
    }

    private void ForgetMarker(object? sender,EventArgs e)=>HideMarker();
    private void HideMarker()
    {
        if(disposed) return;
        watch.Stop();
        if(MarkerVisible) layer.Hide();
    }

    private bool Alive()=>!disposed && !target.IsDisposed && target.IsHandleCreated && target.Handle==original;
    public async Task HoldAsync(ActionKind down,TimeSpan limit,CancellationToken token)
    {
        if(held!=null || !Alive() || limit<=TimeSpan.Zero || limit>TimeSpan.FromMilliseconds(800))
            throw new InvalidOperationException("Invalid test hold");
        token.ThrowIfCancellationRequested();
        ActionKind up=down switch
        {
            ActionKind.KeyDown=>ActionKind.KeyUp,
            ActionKind.MouseDown=>ActionKind.MouseUp,
            _=>throw new ArgumentOutOfRangeException(nameof(down))
        };
        Send(down);
        held=up;
        try { await Task.Delay(limit,token); }
        finally { Release(); }
    }

    public void Release()
    {
        if(held is not {} up) return;
        if(Alive()) Send(up);
        held=null;
    }

    private void Send(ActionKind kind)
    {
        const int point=(60<<16)|160;
        bool ok=kind switch
        {
            ActionKind.MouseDown=>Post(original,0x201,1,point),
            ActionKind.MouseUp=>Post(original,0x202,0,point),
            ActionKind.KeyDown=>Post(original,0x100,(int)Keys.F8,0x00420001),
            ActionKind.KeyUp=>Post(original,0x101,(int)Keys.F8,unchecked((int)0xc0420001)),
            _=>false
        };
        if(!ok) throw new InvalidOperationException("Test target rejected input");
    }

    public void Dispose()
    {
        if(disposed) return;
        try { Release(); }
        finally
        {
            disposed=true;
            target.LocationChanged-=RefreshMarker;
            target.Resize-=RefreshMarker;
            target.HandleDestroyed-=ForgetMarker;
            watch.Dispose();
            layer.Dispose();
        }
    }

    // Share the exact drawing path with the offscreen test. Actual visibility
    // still depends on the desktop compositor and target hit-test.
    internal static void PaintPointer(Graphics g,bool enabled)
    {
        if(!enabled) return;
        Point[] arrow=[new(1,1),new(21,16),new(11,16),new(4,25)];
        g.FillPolygon(Brushes.RoyalBlue,arrow);
        g.DrawPolygon(Pens.Navy,arrow);
    }

    private sealed class PointerLayer:Form
    {
        public PointerLayer()
        {
            FormBorderStyle=FormBorderStyle.None;
            ShowInTaskbar=false;
            StartPosition=FormStartPosition.Manual;
            ClientSize=new(24,28);
            BackColor=TransparencyKey=Color.Magenta;
        }
        protected override bool ShowWithoutActivation=>true;
        protected override CreateParams CreateParams
        {
            // Tool, layered, mouse-transparent, never activate.
            get { var p=base.CreateParams; p.ExStyle|=0x080800a0; return p; }
        }
        protected override void OnPaint(PaintEventArgs e)=>PaintPointer(e.Graphics,true);
    }
}
