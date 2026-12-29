using System.Diagnostics;
using System.Text.Json;

namespace CuaMux.ExecutorTests;

// Only the fixture's own events and simple test predicates leave this form.
internal sealed partial class CounterWindow : Form
{
    private readonly TextBox field=new(){AccessibleName="Fixture Edit",Name="FixtureEdit",Location=new(30,130),Width=310};
    private readonly Button count=new(){Name="FixtureCount",Text="Fixture Count",AccessibleName="Fixture Count",Location=new(30,50),Size=new(180,48)};
    private readonly EventPanel surface=new(){AccessibleName="Mouse area",Location=new(30,190),Size=new(430,110),BackColor=Color.SeaGreen};
    private readonly string path;
    private int hitX,hitY,firstRow,otherRow;
    private bool clientEdges;
    private int clicks,down,up,wheel,wheelDelta,press,release,move,ctrlMoves,activations,modifier;
    private long started,dragMs,releasedTick,lastClickTick;
    private int hotDown,hotUp,hotCtrl;
    private readonly bool interactive;
    protected override bool ShowWithoutActivation=>!interactive;
    // Independent evidence from Windows, not from the manager or its WTS polling code.
    private long sessionLockAt,sessionUnlockAt;
    private bool observeSession;
    [System.Runtime.InteropServices.DllImport("wtsapi32.dll")]
    private static extern bool WTSRegisterSessionNotification(nint window,int flags);
    [System.Runtime.InteropServices.DllImport("wtsapi32.dll")]
    private static extern bool WTSUnRegisterSessionNotification(nint window);

    protected override void WndProc(ref Message m)
    {
        const int sessionChange=0x02B1,locked=7,unlocked=8;
        if(observeSession && m.Msg==sessionChange && (int)m.WParam is locked or unlocked)
        {
            long at=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if(m.WParam==locked) sessionLockAt=at;
            else sessionUnlockAt=at;
            Record();
        }
        base.WndProc(ref m);
    }

    public CounterWindow(string tag,bool foreground,bool large=false,bool observe=false,bool list=false)
    {
        interactive=foreground;
        path=Path.Combine(AppContext.BaseDirectory,tag+".json");
        Text="CuaMux-Check-"+tag;
        AutoScaleMode=AutoScaleMode.None;
        StartPosition=FormStartPosition.Manual;
        ClientSize=new(500,340);
        var work=Screen.PrimaryScreen!.WorkingArea;
        Location=new Point(work.Right-Width-50,work.Bottom-Height-40);
        Controls.AddRange([count,field,surface]);
        if(observe)
        {
            HandleCreated+=(_,_)=>observeSession=WTSRegisterSessionNotification(Handle,0);
            HandleDestroyed+=(_,_)=>
            {
                if(observeSession) WTSUnRegisterSessionNotification(Handle);
                observeSession=false;
            };
        }
        if(list)
        {
            var items=new ListBox {Name="FixtureList",AccessibleName="Fixture List",Location=new(350,40),Size=new(140,130)};
            var other=new ListBox {Name="AnotherList",AccessibleName="Another List",Location=new(216,40),Size=new(120,80)};
            for(int i=0;i<45;i++)
            {
                items.Items.Add($"Row {i}");
                other.Items.Add($"Other {i}");
            }
            Controls.AddRange([items,other]);
            var sample=new System.Windows.Forms.Timer{Interval=40};
            sample.Tick+=(_,_)=>{
                if(items.TopIndex==firstRow && other.TopIndex==otherRow) return;
                otherRow=other.TopIndex;
                firstRow=items.TopIndex;
                Record();
            };
            Disposed+=(_,_)=>sample.Dispose();
            sample.Start();
        }
        if(large)
        {
            var many=new ListBox { AccessibleName="Large test tree",Location=new(350,40),Size=new(140,130) };
            many.Items.AddRange(Enumerable.Range(1,1200).Select(i=>(object)("Fixture "+i)).ToArray());
            Controls.Add(many);
        }
        count.Click+=(_,_)=>{clicks++; lastClickTick=Environment.TickCount64; Record();};
        KeyPreview=true;
        KeyDown+=(_,e)=>{if(e.KeyCode==Keys.F8){down++;if(e.Control)modifier++; Record();}};
        KeyUp+=(_,e)=>{if(e.KeyCode==Keys.F8){up++;Record();}};
        KeyDown+=(_,e)=>{if(e.KeyCode==Keys.F10){hotDown++;if(e.Control) hotCtrl++;Record();}};
        KeyUp+=(_,e)=>{if(e.KeyCode==Keys.F10){hotUp++;Record();}};
        // One verified edit triggers a delayed, externally observable UI change. No
        // second input is needed while the client polls fresh accessibility snapshots.
        var ready=new System.Windows.Forms.Timer{Interval=1500};
        ready.Tick+=(_,_)=>
        {
            ready.Stop();
            count.Text=count.AccessibleName="Fixture Complete";
            Controls.Add(new Button {Text="Fixture Ready",AccessibleName="Fixture Ready",
                Name="FixtureReady",Location=new(240,50),Size=new(180,48),TabStop=false});
        };
        Disposed+=(_,_)=>ready.Dispose();
        field.TextChanged+=(_,_)=>
        {
            if(field.Text=="MuxValue" && !Controls.ContainsKey("FixtureReady")) ready.Start();
            Record();
        };
        MouseWheel+=(_,e)=>{wheel++;wheelDelta+=e.Delta;Record();};
        surface.MouseDown+=(_,e)=>{var p=surface.PointToScreen(e.Location); hitX=p.X-Left; hitY=p.Y-Top; press++;started=Environment.TickCount64;Record();};
        surface.MouseMove+=(_,e)=>{
            if(press<=release) return;
            move++;
            if(ModifierKeys.HasFlag(Keys.Control)) ctrlMoves++;
        };
        surface.MouseHover+=(_,_)=>Record();
        surface.MouseUp+=(_,_)=>{release++;releasedTick=Environment.TickCount64;dragMs=releasedTick-started;Record();};
        Activated+=(_,_)=>{activations++;Record();};
        Shown+=(_,_)=>
        {
            if(interactive) Activate();
            // Exercise native conversion at real screen positions without moving the cursor.
            bool Inside(int x,int y)=>CuaMux.Driver.Windows.InClientArea(Handle,PointToScreen(new Point(x,y)));
            clientEdges=Inside(0,0) && Inside(ClientSize.Width-1,ClientSize.Height-1) &&
                !Inside(12,-1) && !Inside(-1,12) && !Inside(ClientSize.Width,12) && !Inside(12,ClientSize.Height);
            Record();
        };
        var timeout=new System.Windows.Forms.Timer{Interval=180000};
        timeout.Tick+=(_,_)=>Close();
        timeout.Start();
    }
    private void Record()
    {
        var origin=PointToScreen(Point.Empty);
        var monitor=Screen.AllScreens.OrderBy(s=>s.Primary).ThenBy(s=>s.Bounds.X).First();
        int edgeX=monitor.Bounds.Left-(monitor.Bounds.Left==SystemInformation.VirtualScreen.Left?65:0);
        int edgeY=monitor.Bounds.Top+70;
        var row=new {firstRow,otherRow,observeSession,sessionLockAt,sessionUnlockAt,hitX,hitY,clientEdges,edgeX,edgeY,secondary=!monitor.Primary,DeviceDpi,surface.Doubles,surface.Moves,surface.CtrlKey,surface.CtrlFlag,surface.Hover,clicks,down,up,wheel,wheelDelta,press,release,move,ctrlMoves,dragMs,activations,modifier,
            hotDown,hotUp,hotCtrl,started,releasedTick,lastClickTick,
            match=field.Text=="MuxTest",value=field.Text=="MuxValue",x=origin.X-Left,y=origin.Y-Top};
        File.WriteAllText(path+".tmp",JsonSerializer.Serialize(row));
        File.Move(path+".tmp",path,true);
    }
}
