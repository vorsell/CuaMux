using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using CuaMux.Driver;
using CuaMux.Contracts;

namespace CuaMux.ExecutorTests;

// Explicit development probe only. No target selector, foreground fallback or desktop hover.
internal sealed partial class InputProbe : Form
{
    private readonly ListBox items=new() { Name="ScrollList",AccessibleName="ScrollList",Bounds=new(12,110,340,140) };
    private int activations;
    protected override bool ShowWithoutActivation=>true;
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point p);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int cx,int cy,uint flags);

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out int pid);
    private static bool OwnsWindow(nint hwnd,int expected)=>GetWindowThreadProcessId(hwnd,out var pid)!=0 && pid==expected;
    private InputProbe()
    {
        Text="CuaMux · Input check";
        ClientSize=new(370,264);
        StartPosition=FormStartPosition.Manual;
        var work=Screen.PrimaryScreen!.WorkingArea;
        Location=new Point(work.Right-Width-46,work.Bottom-Height-54);
        for(int i=0;i<120;i++) items.Items.Add($"Item {i}");
        Controls.Add(items);
        BackColor=Color.FromArgb(244,249,255);
        Activated+=(_,_)=>activations++;
    }

    internal bool Uncovered(Point local,Size size)
    {
        var p=PointToScreen(local);
        return new[]{p,p+new Size(size.Width-1,0),p+new Size(0,size.Height-1),p+size-new Size(1,1),
            p+new Size(size.Width/2,size.Height/2)}
            .All(q=>WindowFromPoint(q)==Handle);
    }
    private WindowsTrialAdapter? clickMarker;
    private int receiverHits;
    private Point? home;
    // Physical client pixels match the coordinate contract. Sample the actual
    // arrow fill at the intended tip, not arbitrary changes in the client.
    private int MarkerAtTip(WindowsTrialAdapter adapter)
    {
        Point tip=new(160,60);
        if(!Uncovered(tip,new Size(24,28))) return -1;
        var p=PointToScreen(tip);
        if(WindowFromPoint(p+new Size(6,10))!=Handle) return -2;
        using var copy=new Bitmap(24,28);
        using(var g=Graphics.FromImage(copy)) g.CopyFromScreen(p,Point.Empty,copy.Size);
        bool ink=copy.GetPixel(6,10).ToArgb()==Color.RoyalBlue.ToArgb();
        if(ink!=adapter.MarkerVisible) return -3;
        return ink?1:0;
    }

    private bool MoveProbe(string position)
    {
        var primary=Screen.PrimaryScreen!.WorkingArea;
        var other=Screen.AllScreens.FirstOrDefault(s=>!s.Primary);
        home??=Location;
        if(position=="away" && other==null) return false;
        Rectangle work=position=="away"?other!.WorkingArea:primary;
        Point at=position switch
        {
            "away"=>new(work.Left+(work.Width-Width)/2,work.Top+(work.Height-Height)/2),
            "left"=>new(work.Left+60,work.Top+80),
            "right"=>new(work.Right-Width-65,work.Top+80),
            _=>home.Value
        };
        if(!work.Contains(new Rectangle(at,Size))) return false;
        if(position=="right") home=at;
        Location=at;
        return position=="away"?!Screen.FromHandle(Handle).Primary:Screen.FromHandle(Handle).Primary;
    }
    private readonly List<int> events=[];
    protected override void WndProc(ref Message m)
    {
        if((m.Msg is 0x100 or 0x101 && m.WParam==(nint)Keys.F8) ||
           (m.Msg is 0x201 or 0x202 && m.LParam==((60<<16)|160)))
        {
            events.Add(m.Msg);
            if(m.Msg==0x202 && clickMarker!=null && events.Count>=2 && events[^2]==0x201)
            {
                receiverHits++;
                clickMarker.Aim(new(160,60));
            }
            return;
        }
        base.WndProc(ref m);
    }

    private async Task<int> Edges(WindowsTrialAdapter adapter)
    {
        events.Clear();
        await adapter.HoldAsync(ActionKind.KeyDown,TimeSpan.FromMilliseconds(90),CancellationToken.None);
        using var cancel=new CancellationTokenSource(70);
        try { await adapter.HoldAsync(ActionKind.MouseDown,TimeSpan.FromMilliseconds(600),cancel.Token); }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested) { }
        adapter.Release();
        await Task.Delay(90);
        return cancel.IsCancellationRequested && events.SequenceEqual([0x100,0x101,0x201,0x202]) ? 1 : 0;
    }

    public static int Fixture()
    {
        if(!Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
        using var form=new InputProbe();
        using var adapter=new WindowsTrialAdapter(form);
        form.Shown+=async (_,_) =>
        {
            if(!SetWindowPos(form.Handle,-1,0,0,0,0,0x53)) { form.Close(); return; }
            Console.WriteLine(form.Handle.ToInt64());
            while(await Task.Run(Console.ReadLine) is {} step)
            {
                switch(step)
                {
                    case "edges": Console.WriteLine(await form.Edges(adapter)); break;
                    case "aim": Console.WriteLine(adapter.Aim(new(160,60))?1:0); break;
                    case "off": adapter.Enabled=false; Console.WriteLine(adapter.Aim(new(160,60))?1:0); break;
                    case "observe": form.clickMarker=adapter; Console.WriteLine(1); break;
                    case "hits": Console.WriteLine(form.receiverHits); break;
                    case "ink": Console.WriteLine(form.MarkerAtTip(adapter)); break;
                    case "dpi": Console.WriteLine(form.DeviceDpi); break;
                    case "left" or "right" or "away" or "home": Console.WriteLine(form.MoveProbe(step)?1:0); break;
                    case "row": Console.WriteLine(form.items.TopIndex); break;
                    case "reset": form.items.TopIndex=0; Console.WriteLine(form.items.TopIndex); break;
                    case "pixels": Console.WriteLine(form.Patch()); break;
                    default: form.Close(); return;
                }
            }
            form.Close();
        };
        Application.Run(form);
        return form.activations==0 ? 0 : 1;
    }

    // Only measure changed pixels on the synthetic target. No screenshot is saved.
    private int Patch()
    {
        var p=PointToScreen(new(105,12));
        if(!Uncovered(new(105,12),new(136,90))) return -1;
        using var bitmap=new Bitmap(136,90);
        using(var g=Graphics.FromImage(bitmap)) g.CopyFromScreen(p,Point.Empty,bitmap.Size);
        int n=0;
        var background=bitmap.GetPixel(0,0);
        for(int y=0;y<bitmap.Height;y++)
            for(int x=0;x<bitmap.Width;x++) if(bitmap.GetPixel(x,y)!=background) n++;
        return n;
    }

    public static async Task<int> Measure(string file)
    {
        var path=Path.Combine(AppContext.BaseDirectory,"CuaMux.ExecutorTests.exe");
        using var child=Process.Start(new ProcessStartInfo(path,"--input-fixture")
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true
        })!;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var ct=timeout.Token;
        try
        {
            if(!long.TryParse(await child.StandardOutput.ReadLineAsync(ct),out var hwnd) || hwnd<=0 || child.HasExited)
                throw new InvalidOperationException("Missing test window");
            async Task<int> Sample(string step)
            {
                await child.StandardInput.WriteLineAsync(step);
                return int.Parse((await child.StandardOutput.ReadLineAsync(ct))!);
            }
            await using var session=WindowsDriver.Open(file);
            IDriver driver=session;
            string[] tools=["set_agent_cursor","get_agent_cursor_state","hover","move_pointer","scroll",
                "drag","mouse_down","mouse_up","key_down","key_up"];
            Console.WriteLine("Listed "+string.Join(", ",tools.Where(driver.Supports)));
            foreach(var tool in session.Inventory().OfType<JsonObject>())
            {
                var name=tool["name"]!.ToString();
                var schema=tool["inputSchema"]??tool["input_schema"];
                if(name is "click" or "drag" or "hover" or "scroll")
                {
                    var arg=name switch {"click"=>"action","drag"=>"modifier","hover"=>"coordinate_space",_=>"by"};
                    var spec=schema?["properties"]?[arg]?.ToJsonString()??"";
                    Console.WriteLine($"{name} {arg} supported={spec.Length>0}");
                }
            }
            var start=Cursor.Position;
            var active=GetForegroundWindow();
            var pid=child.Id;
            async Task<JsonObject?> Call(string name,object args)
            {
                if(child.HasExited || !OwnsWindow((nint)hwnd,child.Id)) throw new InvalidOperationException("Target changed");
                try
                {
                    var response=await driver.InvokeAsync(name,args,ct);
                    return response["structuredContent"]?.AsObject()??new JsonObject();
                }
                catch(DriverError e) { Console.WriteLine(name+" "+e.Failure); return null; }
            }
            await Task.Delay(250,ct);
            int baseline=await Sample("pixels");
            string label="cursorcheck";
            var opened=await Call("start_session",new { session=label });
            Console.WriteLine($"fixture uncovered={baseline>=0} session={opened!=null}");
            label=opened?["session"]?.ToString()??opened?["session_id"]?.ToString()??label;
            var context=await Call("get_window_state",new { session=label,pid,window_id=hwnd,include_screenshot=true,
                max_image_dimension=0,include_accessibility_tree=false });
            Console.WriteLine("context="+(context!=null));
            foreach(bool enabled in new[]{true,false})
            {
                var requested=await Call("set_agent_cursor",new { session=label,enabled });
                var hover=await Call("hover",new { session=label,target=new { kind="window",pid,window_id=hwnd },x=160,y=60 });
                var state=await Call("get_agent_cursor_state",new { session=label });
                int valid=0,changes=0;
                for(int i=0;i<12;i++)
                {
                    await Task.Delay(60,ct);
                    int current=await Sample("pixels");
                    if(current<0 || baseline!=0) continue;
                    valid++;
                    if(current>0) changes++;
                }
                var pixels=valid==0?"unavailable":$"{changes}/{valid}";
                Console.WriteLine($"cursor requested={enabled} set={requested!=null} state={state?["enabled"]} hover={hover!=null} changed={pixels}");
            }
            if(opened!=null) await Call("end_session",new { session=label });
            var tree=await Call("get_window_state",new {pid,window_id=hwnd,include_screenshot=false,
                include_accessibility_tree=true,tree_format="elements",max_elements=400});
            using var windows=new WindowsDesktopTools();
            var target=windows.Inspect(hwnd,pid,"InputProbe","probe")??throw new InvalidOperationException("Fixture gone");
            var snapshot=TreeReader.Read(tree!,target.Info);
            var list=snapshot.Tree.Nodes.Single(r=>r.AutomationId=="ScrollList");
            var step=new ClientStep(ActionKind.ScrollControl,Snapshot:snapshot.Tree.Id,Element:list.Id,Direction:"down",Amount:3);
            step.Validate();
            var call=Actions.Map(target,step,snapshot,null);
            int before=await Sample("row");
            var result=await Call(call.Name,call.Args);
            await Task.Delay(240,ct);
            int after=await Sample("row");
            Console.WriteLine($"control scroll ok={result!=null} path={result?["path"]} top={before}->{after}");
            if(result==null || after<=before) throw new InvalidOperationException("No observed scroll");
            await Sample("reset");
            var wheel=await Call("scroll",new {pid,window_id=hwnd,x=160,y=170,direction="down",amount=3,delivery_mode="background"});
            await Task.Delay(240,ct);
            Console.WriteLine($"window scroll ok={wheel!=null} path={wheel?["path"]} top=0->{await Sample("row")}");
            if(await Sample("edges")!=1) throw new InvalidOperationException("Unpaired message sequence");
            Console.WriteLine("PASS private F8 down/up at deadline, mouse down/up on cancellation");
            int showing=await Sample("aim");
            await Task.Delay(150,ct);
            int marker=await Sample("pixels");
            if(await Sample("off")!=0) throw new InvalidOperationException("Disable failed");
            await Task.Delay(150,ct);
            int hidden=await Sample("pixels");
            if(showing==0 || baseline!=0 || marker<0 || hidden<0)
                Console.WriteLine("SKIP overlay pixel verification: test surface unavailable");
            else Console.WriteLine($"private overlay enabled={showing} pixels={marker} off={hidden}");
            if(showing==1 && baseline==0 && marker>=0 && hidden>=0 && (marker<60 || hidden!=0))
                throw new InvalidOperationException("Overlay comparison failed");
            Console.WriteLine($"foreground unchanged={GetForegroundWindow()==active} system pointer unchanged={start==Cursor.Position}");
        }
        catch(Exception e) { Console.WriteLine("FAIL "+e.Message); return 1; }
        finally
        {
            child.StandardInput.Close();
            if(!child.WaitForExit(5000)) throw new TimeoutException("Fixture still running");
        }
        Console.WriteLine("fixture status="+child.ExitCode);
        return child.ExitCode;
    }
}
