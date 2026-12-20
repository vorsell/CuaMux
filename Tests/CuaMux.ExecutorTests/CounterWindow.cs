using System.Diagnostics;
using System.Text.Json;

namespace CuaMux.ExecutorTests;

// Only the fixture's own events and simple test predicates leave this form.
internal sealed class CounterWindow : Form
{
    private readonly TextBox field=new(){AccessibleName="Fixture Edit",Name="FixtureEdit",Location=new(30,130),Width=310};
    private readonly Button count=new(){Text="Fixture Count",AccessibleName="Fixture Count",Location=new(30,50),Size=new(180,48)};
    private readonly Panel surface=new(){AccessibleName="Mouse area",Location=new(30,190),Size=new(430,110),BackColor=Color.SeaGreen};
    private readonly string path;
    private int clicks,down,up,wheel,press,release,move,activations,modifier;
    private long started,dragMs,releasedTick,lastClickTick;
    private int hotDown,hotUp,hotCtrl;
    private readonly bool interactive;
    protected override bool ShowWithoutActivation=>!interactive;
    public CounterWindow(string tag,bool foreground,bool large=false)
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
        field.TextChanged+=(_,_)=>Record();
        MouseWheel+=(_,_)=>{wheel++;Record();};
        surface.MouseDown+=(_,_)=>{press++;started=Environment.TickCount64;Record();};
        surface.MouseMove+=(_,e)=>{if(press>release)move++;};
        surface.MouseUp+=(_,_)=>{release++;releasedTick=Environment.TickCount64;dragMs=releasedTick-started;Record();};
        Activated+=(_,_)=>{activations++;Record();};
        Shown+=(_,_)=>{ if(interactive) Activate(); Record(); };
        var timeout=new System.Windows.Forms.Timer{Interval=180000};
        timeout.Tick+=(_,_)=>Close();
        timeout.Start();
    }
    private void Record()
    {
        var origin=PointToScreen(Point.Empty);
        var row=new {clicks,down,up,wheel,press,release,move,dragMs,activations,modifier,
            hotDown,hotUp,hotCtrl,started,releasedTick,lastClickTick,
            match=field.Text=="MuxTest",value=field.Text=="MuxValue",x=origin.X-Left,y=origin.Y-Top};
        File.WriteAllText(path+".tmp",JsonSerializer.Serialize(row));
        File.Move(path+".tmp",path,true);
    }
}
