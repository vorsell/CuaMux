using System.Text.Json.Nodes;
using CuaMux.Contracts;
using CuaMux.Driver;
using CuaMux.Manager;
using CuaMux.Transport;

namespace CuaMux.ExecutorTests;

internal static class Suite
{
    [STAThread]
    public static int Main(string[] args)
    {
        if(args is ["--fixture" or "--foreground" or "--large",var tag] && Guid.TryParseExact(tag,"N",out _))
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.Run(new CounterWindow(tag,args[0]=="--foreground",args[0]=="--large"));
            return 0;
        }
        if(args.Length!=0) return 2;
        int passed=0,failed=0;
        void Test(string name,Action body)
        {
            try { body(); Console.WriteLine("PASS "+name); passed++; }
            catch(Exception ex) { failed++; Console.WriteLine("FAIL "+name+" "+ex); }
        }
        var rect=new Bounds(-1900,40,1200,800);
        var win=new WindowInfo("w","fake",28,"test",Privilege.Standard,rect,144,"normal",false);
        var target=new Target(new Identity(157,28,90,7,"demo",5),win);
        var region=new FrameInfo("frame",200,100,new(80,20,400,200),rect,144);
        var one=new AxNode("b","Button","Count","1",true,true,1,null,null,null);
        var tree=new AxTree("snap",[one],true);
        var native=new NativeTree(tree,new(){{"b","local-token"}},win);
        var a=new Caller(new("actor"),"a");
        var b=new Caller(new("other"),"b");
        var left=new CuaMux.Manager.Binding(a,"w","g",0,90);
        var right=new CuaMux.Manager.Binding(b,"w","g",0,90);
        var click=new ClientStep(ActionKind.Click,Snapshot:"snap",Element:"b");
        Test("driver missing and invalid binary fail before load",()=>
        {
            Reject(()=>new DriverSession(Path.Combine(AppContext.BaseDirectory,"Absent.dll")));
            Reject(()=>new DriverSession(typeof(Suite).Assembly.Location));
        });
        Test("physical frame, negative screen origin, crop, scale and bounds",()=>
        {
            Check(region.Map(150,25)==(380,70));
            Reject(()=>region.Map(200,0)); Reject(()=>region.Map(-1,0));
            var pt=new ClientStep(ActionKind.Click,Frame:"frame",X:150,Y:25);
            var args=Actions.Map(target,pt,null,region).Args;
            Check((int)args["x"]==380 && (int)args["y"]==70);
            Reject(()=>Actions.Map(target,pt,null,region with { Dpi=96 }));
            Reject(()=>Actions.Map(target,pt,null,region with { Window=rect with { X=20 } }));
        });
        Test("PNG cropping and downscale use native image pixels, refuse out-of-bounds",()=>
        {
            using var bmp=new Bitmap(400,200);
            using(var g=Graphics.FromImage(bmp))g.Clear(Color.Azure);
            using var s=new MemoryStream(); bmp.Save(s,System.Drawing.Imaging.ImageFormat.Png);
            var raw=new JsonObject { ["content"]=new JsonArray(new JsonObject
                { ["type"]="image", ["data"]=Convert.ToBase64String(s.ToArray()) }) };
            var op=new ClientStep(ActionKind.Capture,Region:[10,10,200,100],MaxDimension:100);
            var result=Images.Read(raw,win,op);
            Check(result.Frame.Width==100 && result.Frame.Height==50 && result.Data[0]==137);
            Reject(()=>Images.Read(raw,win,op with {Region=[300,0,101,40]}));
        });
        Test("desktop attachment round-trips missing optional AX attributes and unknown completeness",()=>
        {
            var original = new AxTree("a",[one with { Value=null,Screen=null,Window=null,Parent=null }],null);
            var decoded = DesktopPayload.Decode<AxTree>(DesktopPayload.Encode(original));
            Check(decoded.Nodes.Single()==original.Nodes.Single() && decoded.Complete==null);
            var request=new Execute(new("a","g"),0,new("w","g"),[new(StepKind.Desktop,Operation:click)],1000,1000);
            var round=Wire.Decode<Execute>(Wire.Encode(request));
            round.Validate();
            Check(round.Steps[0].Operation==click);
        });
        Test("tree token isolation, observations, password masking and incomplete metadata",()=>
        {
            var raw=JsonNode.Parse("""{"truncated":true,"elements":[{"label":"Test","role":"Button","element_token":"secret-token","frame":{"x":-1890,"y":65,"w":60,"h":20}}],"observations":[{"role":"Password","value":"hidden"}]}""")!.AsObject();
            var parsed=TreeReader.Read(raw,win);
            Check(parsed.Tree.Complete==false && parsed.Tree.Nodes[0].Window==new Bounds(10,25,60,20));
            Check(parsed.Tokens.Count==1 && parsed.Tree.Nodes[1].Value==null);
            string message=Wire.Value(parsed.Tree).GetRawText();
            Check(!message.Contains("secret-token") && !message.Contains("hidden"));
        });
        Test("same-window refresh invalidates other writes while preserving old reads",()=>
        {
            var store=new Trees();
            store.Save(left,tree,new());
            store.Check(left,click);
            Reject(()=>store.Check(right,click));
            store.Save(right,tree with { Id="other" },new());
            Reject(()=>store.Check(left,click));
            var cached=store.Read(left,new(CommandKind.Snapshot,Id:"snap"))();
            Check(!Wire.Value(cached).GetProperty("actionable").GetBoolean());
            Reject(()=>store.Read(right,new(CommandKind.Snapshot,Id:"snap")));
        });
        Test("LRU protects each current tree and never reassigns an evicted id",()=>
        {
            var store=new Trees(); var cfg=new DesktopSettings(Snapshots:3);
            store.Save(left,tree,cfg);
            foreach(string id in new[]{"2","3"}) store.Save(left,tree with { Id=id },cfg);
            store.Read(left,new(CommandKind.Snapshot,Id:"snap"))();
            store.Save(left,tree with { Id="4" },cfg);
            Reject(()=>store.Read(left,new(CommandKind.Snapshot,Id:"2")));
            Check(left.Snapshot=="4");
            var big=new AxTree("large",Enumerable.Range(0,500).Select(i=>one with {Id=i.ToString(),Name=new string('x',600)}).ToArray(),true);
            store.Save(right,big,cfg with {CacheMiB=1});
            Reject(()=>store.Save(left,big with { Id="large2" },cfg with {CacheMiB=1}));
            Check(right.Snapshot=="large" && left.Snapshot=="4");
        });
        Test("tree search, per-parent continuation and ambiguous difference",()=>
        {
            var many=new AxTree("m",Enumerable.Range(0,120).Select(i=>one with {Id=i.ToString(),Name="Item"+i,Parent="b"}).ToArray(),null);
            var v=Wire.Value(Trees.View(many,false,new(CommandKind.Find,Search:"^item",Regex:true,MaxChildren:50)));
            Check(v.GetProperty("nextOffset").GetInt32()==50 && v.GetProperty("matches").GetInt32()==120);
            var next=Wire.Value(Trees.View(many,false,new(CommandKind.Snapshot,Offset:50,Count:10)));
            Check(next.GetProperty("nodes")[0].GetProperty("id").GetString()=="50");
            var diff=Wire.Value(Trees.Diff(tree,many,new(CommandKind.Diff)));
            Check(diff.GetProperty("changes")[0].GetProperty("kind").GetString()=="ambiguous");
            Reject(()=>Trees.View(tree,true,new(CommandKind.Find,Search:"(",Regex:true)));
        });
        Test("in-flight probe stays pending, shares work and never replaces the subsequent tree",
            ()=>ProbeTest.CheckAsync().GetAwaiter().GetResult());
        Test("probe distinguishes empty, title bar, interactive and inaccessible controls",()=>
        {
            Check(Trees.Describe(new("a",[],null)).State=="empty");
            Check(Trees.Describe(new("b",[one with {Id="bar",Role="TitleBar"},one with {Parent="bar"}],true)).State=="limited");
            Check(Trees.Describe(tree).Coverage=="interactive");
            Check(Trees.Describe(tree with {Nodes=[one with {Actionable=false}]}).Coverage=="content");
        });
        Test("control operations require the current token, geometry and delivery mode",()=>
        {
            var mapped=Actions.Map(target,click,native,null);
            Check(mapped.Name=="click" && mapped.Args["delivery_mode"].Equals("background"));
            Reject(()=>Actions.Map(target,click with {Snapshot="old"},native,null));
            Reject(()=>Actions.Map(target with {Info=win with { State="maximized"}},click,native,null));
            Reject(()=>Actions.Map(target,new(ActionKind.ScrollControl),native,null));
            Check(Actions.Map(target,click with {Action=ActionKind.SetValue,Text="changed"},native,null).Name=="set_value");
            Check(DriverSession.Classify("background_unavailable")==Failure.BackgroundUnavailable);
        });
        Test("drag durations, modifiers, wheel and no hidden down/up pairs",()=>
        {
            foreach(int ms in new[]{1,300,1000,1234,3000})
            {
                var step=new ClientStep(ActionKind.Drag,Frame:"frame",X:1,Y:2,ToX:180,ToY:70,DurationMs:ms);
                step.Validate();
                Check((int)Actions.Map(target,step,null,region).Args["duration_ms"]==ms);
            }
            new ClientStep(ActionKind.Press,Key:"f8",Modifiers:["ctrl","shift"]).Validate();
            Reject(()=>new ClientStep(ActionKind.Press,Key:"f8",Modifiers:["ctrl","ctrl"]).Validate());
            Reject(()=>new ClientStep(ActionKind.Scroll,Frame:"frame",X:1,Y:1,Direction:"down",Amount:51).Validate());
            foreach(var op in new[]{ActionKind.KeyDown,ActionKind.KeyUp,ActionKind.MouseDown,ActionKind.MouseUp})
                Check(new ClientStep(op).Unsupported);
        });
        Test("stop overtakes pending desktop input and uncertain delivery remains unknown",()=>
        {
            var scope=new Scope("instance","g");
            var req=new Execute(scope,0,new("win","g"),[new(StepKind.Desktop,Operation:click)],3000,Environment.TickCount64+3000);
            var gate=new ExecutionGate(scope,new(Support.Supported,Support.Supported,Support.Supported,Support.Unknown,Support.Unknown));
            using var work=gate.Admit("1",req);
            gate.Abort();
            Check(work.TryDispatch(0,true,()=>throw new Exception())==Failure.Stopped);
            var lost=ExecutionResult.Interrupted(req,Failure.Disconnected,true);
            lost.Match(req);
            Check(lost.Steps[0].Dispatch==Dispatch.Unknown);
        });
        Test("window observations, unavailable geometry and ambiguous readback",()=>
        {
            var op=new ClientStep(ActionKind.Move,X:-1900,Y:40);
            op.Validate();
            Check(CuaMux.Driver.Windows.Changed(op,win) && !CuaMux.Driver.Windows.Changed(op,win with {Bounds=rect with {X=10}}));
            Check(CuaMux.Driver.Windows.Changed(new(ActionKind.Close),null));
            Reject(()=>new ClientStep(ActionKind.Resize,Width:200).Validate());
        });
        Console.WriteLine($"total={passed+failed} passed={passed} failed={failed}");
        return failed==0?0:1;
    }
    private static void Check(bool valid) { if(!valid)throw new InvalidOperationException(); }
    private static void Reject(Action action)
    {
        try { action(); } catch(Exception ex) when(ex is ProtocolException or DriverError) {return;}
        throw new InvalidOperationException("Rejection expected");
    }
}
