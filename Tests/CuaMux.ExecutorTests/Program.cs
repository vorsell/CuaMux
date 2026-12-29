using CuaMux.Platform;
using System.Text.Json.Nodes;
using CuaMux.Contracts;
using CuaMux.Driver;
using CuaMux.Manager;
using CuaMux.Transport;

namespace CuaMux.ExecutorTests;

internal static partial class Suite
{
    [STAThread]
    public static int Main(string[] args)
    {
        if(args is ["--thumbnails",var thumbnailTag] && Guid.TryParseExact(thumbnailTag,"N",out _))
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.Run(new ThumbnailWindow(thumbnailTag));
            return 0;
        }
        if(args is ["--fixture" or "--foreground" or "--trial-front" or "--large" or "--list" or "--interruption",var tag] && Guid.TryParseExact(tag,"N",out _))
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            using var fixture=new CounterWindow(tag,args[0]=="--foreground",args[0]=="--large",args[0]=="--interruption",args[0]=="--list");
            if(args[0]=="--trial-front") fixture.PromptForTrial();
            Application.Run(fixture);
            return 0;
        }
        if(args is ["--measure-mouse",var library,var mode] && mode is "foreground" or "background" or "extended-front" or "extended-back")
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            return CounterWindow.Measure(library,mode).GetAwaiter().GetResult();
        }
        if(args is ["--measure-overlay"])
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            return InputProbe.MeasureOverlay();
        }
        if(args is ["--input-fixture"] or ["--measure-input",_])
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            return args.Length==1 ? InputProbe.Fixture() : InputProbe.Measure(args[1]).GetAwaiter().GetResult();
        }
        if(args is ["--since-fixture"])
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            return SinceProbe.Fixture();
        }
        if(args is ["--measure-since",var path])
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            return SinceProbe.Measure(path).GetAwaiter().GetResult();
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
        var target=new Target(new Win32Identity(157,28,90,7,"demo",5),win);
        var region=new FrameInfo("frame",200,100,new(80,20,400,200),rect,144);
        var one=new AxNode("b","Button","Count","1",true,true,1,null,null,null);
        var tree=new AxTree("snap",[one],true);
        var native=new NativeTree(tree,new(){{"b","local-token"}},win);
        var a=new Caller(new("actor"),"a");
        var b=new Caller(new("other"),"b");
        var left=new CuaMux.Manager.Binding(a,"w","g",0,90);
        var right=new CuaMux.Manager.Binding(b,"w","g",0,90);
        var click=new ClientStep(ActionKind.Click,Snapshot:"snap",Element:"b");
        Test("Windows lab pointer paints only inside the enabled sprite",()=>
        {
            using var sprite=new Bitmap(24,28);
            using(var g=Graphics.FromImage(sprite)) WindowsTrialAdapter.PaintPointer(g,false);
            Check(sprite.GetPixel(6,10).A==0);
            using(var g=Graphics.FromImage(sprite)) WindowsTrialAdapter.PaintPointer(g,true);
            Check(sprite.GetPixel(6,10).ToArgb()==Color.RoyalBlue.ToArgb() &&
                  sprite.GetPixel(23,27).A==0 && sprite.GetPixel(0,0).A==0);
        });
        Test("driver missing and invalid binary fail before load",()=>
        {
            Reject(()=>WindowsDriver.Open(Path.Combine(AppContext.BaseDirectory,"Absent.dll")));
            Reject(()=>WindowsDriver.Open(typeof(Suite).Assembly.Location));
        });
        Test("scaled clicks select the source pixel center and normalized fractions use both endpoints",()=>
        {
            var small=new FrameInfo("small",100,50,new(20,10,800,400),rect,144);
            Check(small.Map(0,0)==(24,14) && small.Map(99,49)==(816,406));
            var odd=small with {Width=93,Height=57,Source=new(3,4,307,181)};
            for(int x=0;x<odd.Width;x++)
            {
                var p=odd.Map(x,28);
                Check(p.X==3+(int)Math.Floor((x+0.5)*307/93));
                Check(FrameGeometry.Project(odd,new(p.X,p.Y,1,1)) is {} box &&
                    box.Contains(x-box.X,28-box.Y));
            }
            Check(FrameGeometry.Point(small,0.004,0.902,"normalized")==(5,721));
            Check(FrameGeometry.Point(small,0,1,"normalized")==(0,799));
            Check(FrameGeometry.Point(small,1,0,"normalized")==(1199,0));
        });
        Test("physical frame, negative screen origin, crop, scale and bounds",()=>
        {
            Check(region.Map(150,25)==(381,71));
            Reject(()=>region.Map(200,0)); Reject(()=>region.Map(-1,0));
            var pt=new ClientStep(ActionKind.Click,Frame:"frame",X:150,Y:25);
            var args=Actions.Map(target,pt,null,region).Args;
            Check((int)args["x"]==381 && (int)args["y"]==71);
            Reject(()=>Actions.Map(target,pt,null,region with { Dpi=96 }));
            Reject(()=>Actions.Map(target,pt,null,region with { Window=rect with { X=20 } }));
        });
        Test("native screenshot request bypasses driver scaling for captures only",()=>
        {
            var shot=new ClientStep(ActionKind.Capture,MaxDimension:900);
            var args=Actions.Map(target,shot,null,null).Args;
            Check(args["max_image_dimension"] is 0 && !args.ContainsKey("max_dimension"));
            foreach(var kind in new[]{ActionKind.Probe,ActionKind.Tree})
                Check(!Actions.Map(target,new(kind),null,null).Args.ContainsKey("max_image_dimension"));
        });
        Test("large window native capture maps a scaled screenshot to the same client and driver point",()=>
        {
            var outer=new Bounds(0,0,1920,1080);
            var visible=new Bounds(7,0,1906,1073);
            Check(CaptureBounds.Match(outer,visible,1568,882,96)==null);
            var area=CaptureBounds.Match(outer,visible,1904,1071,96);
            Check(area==new Bounds(8,1,1904,1071));
            var frame=new FrameInfo("full",900,506,new(0,0,1904,1071),outer,96,area);
            var info=win with {Bounds=outer,Client=new(8,31,1904,1041),Dpi=96};
            var point=new ClientStep(ActionKind.Click,Frame:"full",X:118,Y:497);
            var head=target with { Info=info };
            Check(Actions.Point(info,point,frame)==(258,1054));
            Check(Actions.Point(info,point with {Space="client",X=250,Y=1023},frame)==(258,1054));
            var args=Actions.Map(head,point,null,frame).Args;
            Check((int)args["x"]==250 && (int)args["y"]==1053 && (string)args["delivery_mode"]=="background");
        });
        Test("PNG cropping and downscale use native image pixels, refuse out-of-bounds",()=>
        {
            using var bmp=new Bitmap(400,200);
            using(var g=Graphics.FromImage(bmp))g.Clear(Color.Azure);
            using var s=new MemoryStream(); bmp.Save(s,System.Drawing.Imaging.ImageFormat.Png);
            var raw=new JsonObject { ["content"]=new JsonArray(new JsonObject
                { ["type"]="image", ["data"]=Convert.ToBase64String(s.ToArray()) }) };
            var op=new ClientStep(ActionKind.Capture,Region:[10,10,200,100],MaxDimension:100);
            var result=Images.Read(CaptureSource.Decode(raw),win,op);
            Check(result.Frame.Width==100 && result.Frame.Height==50 && result.Data[0]==137);
            Reject(()=>Images.Read(CaptureSource.Decode(raw),win,op with {Region=[300,0,101,40]}));
            var exact=win with { Bounds=new(0,0,400,200) };
            raw["structuredContent"]=new JsonObject { ["screenshot_width"]=400, ["screenshot_height"]=200 };
            var jpeg=Images.Read(CaptureSource.Decode(raw),exact,op with {Format="jpeg"});
            Check(jpeg.Data[0]==255 && FrameGeometry.ToWindow(jpeg.Frame)==new FrameMapping(10,10,2,2));
            foreach(var bad in new[]{"{\"frame_scale\":0.8}","{\"screenshot_original_width\":500}",
                "{\"screenshot_height\":199}","{\"screenshot_frame_valid\":false}"})
            {
                raw["structuredContent"]=JsonNode.Parse(bad);
                var unmapped=Images.Read(CaptureSource.Decode(raw),exact,op);
                Check(unmapped.Data.Length>0 && FrameGeometry.ToWindow(unmapped.Frame)==null);
                Reject(()=>unmapped.Frame.Map(0,0));
            }
        });
        Test("four coordinate spaces agree on a cropped negative monitor, normalized endpoints and mixed DPI",()=>
        {
            var op=new ClientStep(ActionKind.MovePointer,Frame:"frame",Foreground:true,X:150,Y:25);
            Check(Actions.Point(win,op,region)==(381,71));
            Check(Actions.Point(win,op with {Space="window",X=381,Y=71},region)==(381,71));
            Check(Actions.Point(win,op with {Space="screen",X=-1519,Y=111},region)==(381,71));
            Check(Actions.Point(win,op with {Space="normalized",X=0.5,Y=1},region)==(600,799));
            Reject(()=>Actions.Point(win,op with {Space="screen",X=-1901},region));
            Reject(()=>Actions.Point(win,op with {Space="normalized",Y=1.001},region));
            Reject(()=>Actions.Point(win with {Dpi=120},op,region));
            Reject(()=>(op with {X=1.2}).Validate());
            Reject(()=>new ClientStep(ActionKind.Drag,Frame:"frame",X:1,Y:1,ToX:3,ToY:-1).Validate());
            Check((op with {Foreground=false}).Unsupported);
        });
        Test("visible frame origin matches custom chrome and high DPI without guessing partial clips",()=>
        {
            var outer=new Bounds(352,140,1216,808);
            var visible=new Bounds(359,140,1202,801);
            Check(CaptureBounds.DriverArea(outer,visible)==new Bounds(8,1,1200,799));
            Check(CaptureBounds.DriverArea(outer,null)==new Bounds(0,0,outer.Width,outer.Height));
            Check(CaptureBounds.Match(outer,visible,1200,799,96)==new Bounds(8,1,1200,799));
            Check(CaptureBounds.Match(outer,visible,1198,797,192)==new Bounds(9,2,1198,797));
            Check(CaptureBounds.Match(outer,visible,1180,799,96)==null);
            Check(CaptureBounds.Match(outer,visible,1201,800,96)==null);
        });
        Test("offset screenshot, window, AX, screen and drag endpoints share the same physical origin",()=>
        {
            var inset=region with {ImageBounds=new(8,1,1184,791)};
            var op=new ClientStep(ActionKind.Drag,Frame:"frame",Space:"screen",X:-1512,Y:111,ToX:-1412,ToY:211);
            var args=Actions.Map(target,op,null,inset).Args;
            Check((int)args["from_x"]==380 && (int)args["from_y"]==70 && (int)args["to_x"]==480 && (int)args["to_y"]==170);
            Check(FrameGeometry.Point(inset,150,25,null)==(389,72));
            Check(FrameGeometry.Project(inset,new(388,71,2,2))==new Bounds(150,25,1,1));
            Reject(()=>FrameGeometry.Point(inset,2,3,"window"));
            Reject(()=>FrameGeometry.Point(inset with {ImageBounds=new(0,0,0,0)},22,23,"window"));
        });
        Test("AX projection clips partial controls and invalidates stale views",()=>
        {
            Check(FrameGeometry.Project(region,new(72,17,21,16))==new Bounds(0,0,7,7));
            Check(FrameGeometry.Project(region,new(500,90,10,10))==null);
            var session=new CuaMux.Manager.Binding(a,"w","g",0,90){Details=win,Frame=region};
            var store=new Trees();
            store.Save(session,new("old",[one with {Window=new(380,70,25,17)}]),new());
            var read=store.Read(session,new(CommandKind.Element,Element:"b",Projection:"frame"),10,out var valid);
            Check(valid() && Wire.Value(read()).GetProperty("node").GetProperty("screenshot").GetProperty("x").GetInt32()==150);
            session.Frame=null;
            Check(!valid());
            Reject(()=>store.Read(session,new(CommandKind.Find,Projection:"frame")));
        });
        Test("snapshot LRU refreshes on read and summaries omit details without dropping counts",()=>
        {
            var session=new CuaMux.Manager.Binding(a,"w","g",0,90);
            var store=new Trees();
            var opts=new DesktopSettings(Snapshots:3);
            foreach(var id in new[]{"a","b","c"}) store.Save(session,tree with {Id=id},opts);
            store.Read(session,new(CommandKind.Snapshot,Id:"a"))();
            store.Save(session,tree with {Id="d"},opts);
            Reject(()=>store.Read(session,new(CommandKind.Snapshot,Id:"b")));
            var next=new AxTree("next",[one with {Value="different"}],true);
            var summary=Wire.Value(Trees.Diff(tree,next,new(CommandKind.Diff,Summary:true)));
            Check(summary.GetProperty("counts").GetProperty("changed").GetInt32()==1 && summary.GetProperty("changes").GetArrayLength()==0);
            var paths=Wire.Value(Trees.Diff(tree,next,new(CommandKind.Diff,Paths:true)));
            Check(paths.GetProperty("changes")[0].GetProperty("path").GetString()!.Contains("Count"));
        });
        Test("JPEG encoding with quality, invalid PNG quality and unsupported mouse combinations",()=>
        {
            using var bmp=new Bitmap(100,50);
            using var s=new MemoryStream();
            bmp.Save(s,System.Drawing.Imaging.ImageFormat.Png);
            var raw=new JsonObject { ["content"]=new JsonArray(new JsonObject
                { ["type"]="image", ["data"]=Convert.ToBase64String(s.ToArray()) }) };
            var op=new ClientStep(ActionKind.Capture,Format:"jpeg",Quality:76,MaxDimension:50);
            op.Validate();
            var jpeg=Images.Read(CaptureSource.Decode(raw),win,op);
            Check(jpeg.Data[0]==255 && jpeg.Data[1]==216 && jpeg.Frame.Width==50);
            Reject(()=>(op with {Format="png"}).Validate());
            Reject(()=>(op with {Quality=0}).Validate());
            Check(new ClientStep(ActionKind.Click,Modifiers:["ctrl"]).Unsupported);
            var twice=new ClientStep(ActionKind.DoubleClick,Frame:"frame",X:12,Y:32);
            twice.Validate();
            Check(!twice.Unsupported && (twice with {Modifiers=["ctrl"]}).Unsupported);
            var call=Actions.Map(target,twice,null,region);
            Check(call.Name=="click" && call.Args["count"] is 2 && call.Args["delivery_mode"] is "background");
            var front=Actions.Map(target,twice with {Foreground=true},null,region);
            Check(front.Name=="click" && front.Args["count"] is 2 && front.Args["delivery_mode"] is "foreground");
            var modified=twice with {Action=ActionKind.Click,Foreground=true,Modifiers=["ctrl"]};
            modified.Validate();
            var single=Actions.Map(target,modified,null,region);
            Check(single.Name=="click" && single.Args.ContainsKey("modifier") && !single.Args.ContainsKey("count"));
            Reject(()=>Actions.Map(target,modified with {Foreground=false},null,region));
            Reject(()=>Actions.Map(target,modified with {Modifiers=["win"]},null,region));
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
        AxCases(Test,win);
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
        Test("subtree find includes its root and keeps paging local to that subtree",()=>
        {
            var branch=new AxTree("branch",[one, one with {Id="child",Parent="b",Depth=2},
                one with {Id="sibling"}],true);
            var find=new ClientCommand(CommandKind.Find,Node:"b",Count:1,ExactName:"Count");
            var hits=Wire.Value(Trees.View(branch,true,find));
            Check(hits.GetProperty("matches").GetInt32()==2 &&
                hits.GetProperty("nodes")[0].GetProperty("id").GetString()=="b");
            var tail=Wire.Value(Trees.View(branch,true,find with {Offset=1}));
            Check(tail.GetProperty("nodes")[0].GetProperty("id").GetString()=="child");
            Check(Wire.Value(Trees.View(branch,true,find with {Depth=0})).GetProperty("matches").GetInt32()==1);
            var browse=Wire.Value(Trees.View(branch,true,new(CommandKind.Snapshot,Node:"b",Depth:0)));
            Check(browse.GetProperty("nodes")[0].GetProperty("id").GetString()=="child");
        });
        Test("diff treats state order as irrelevant and records missing or clipped text",()=>
        {
            var original=one with {Name="",States=["focused","checked"]};
            var old=new AxTree("old",[original],true);
            int Total(AxNode other)=>Wire.Value(Trees.Diff(old,new("next",[other],true),
                new(CommandKind.Diff))).GetProperty("total").GetInt32();
            Check(Total(original with {States=["checked","focused"]})==0);
            Check(Total(original with {NameMissing=true})==1);
            Check(Total(original with {ValueTruncated=true})==1);
            Check(Total(original with {UpstreamTruncated=true})==1);
            var moved=original with {Screen=new(22,34,200,40)};
            var diff=Wire.Value(Trees.Diff(old,new("next",[moved],true),new(CommandKind.Diff)));
            Check(diff.GetProperty("changes")[0].GetProperty("geometryOnly").GetBoolean());
        });
        Test("duplicate controls never report the first sibling as the confirmed change",()=>
        {
            var before=new AxTree("old",[one,one with {Id="other"}],true);
            var after=new AxTree("new",[one,one with {Id="other",Value="2"}],true);
            var change=Wire.Value(Trees.Diff(before,after,new(CommandKind.Diff))).GetProperty("changes")[0];
            Check(change.GetProperty("kind").GetString()=="ambiguous" &&
                (!change.TryGetProperty("before",out var id) || id.ValueKind==System.Text.Json.JsonValueKind.Null) &&
                (!change.TryGetProperty("after",out id) || id.ValueKind==System.Text.Json.JsonValueKind.Null));
        });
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
            Check(DriverSession.Classify("facility_unavailable")==Failure.Unsupported);
        });
        Test("control scroll requires fresh element, input grant and background mode",()=>
        {
            var op=click with {Action=ActionKind.ScrollControl,Direction="down"};
            op.Validate();
            Check(!op.Unsupported && !op.Coordinate && op.Writes && Permission.Required(op.Action)==Ability.Input);
            var call=Actions.Map(target,op,native,null);
            Check(call.Name=="scroll" && call.Args["element_token"].Equals("local-token") &&
                !call.Args.ContainsKey("x") && call.Args["delivery_mode"].Equals("background") &&
                call.Args["direction"].Equals("down") && (int)call.Args["amount"]==3);
            Reject(()=>(op with { Foreground=true }).Validate());
            Reject(()=>(op with { Element=null,Snapshot=null }).Validate());
            Reject(()=>(op with { Direction="next" }).Validate());
            Reject(()=>(op with { Amount=51 }).Validate());
            Reject(()=>(op with { X=3,Y=5 }).Validate());
            Reject(()=>Actions.Map(target,op with { Snapshot="old" },native,null));
            Reject(()=>Actions.Map(target,op with { Element="missing" },native,null));
            Reject(()=>Actions.Map(target with { Info=win with { Dpi=96 } },op,native,null));
        });
        Test("Windows trial maps only explicit wheel units and Ctrl drag in the requested mode",()=>
        {
            var t=target with {Info=win with {Client=new(5,30,1100,700)}};
            var area=new Bounds(3,0,1194,800);
            var page=WindowsTrialAdapter.MapTrial(t,area,false,"page");
            var line=WindowsTrialAdapter.MapTrial(t,area,true,"line");
            var drag=WindowsTrialAdapter.MapTrial(t,area,true,"ctrl-drag");
            Check(page.Name=="scroll" && page.Args["by"].Equals("page") &&
                page.Args["delivery_mode"].Equals("background") && page.Args["amount"].Equals(1));
            Check(line.Args["by"].Equals("line") && line.Args["delivery_mode"].Equals("foreground"));
            Check(drag.Name=="drag" && drag.Args["from_x"].Equals(112) && drag.Args["to_x"].Equals(342) &&
                  drag.Args["modifier"] is string[] data && data is ["ctrl"] && !drag.Args.ContainsKey("modifiers"));
            Reject(()=>WindowsTrialAdapter.MapTrial(t,area,false,"other"));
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
        Test("Driver missing screenshot classifications survive the wire and confirm no dispatch",()=>
        {
            var request=new Execute(new("instance","g"),0,new("win","g"),
                [new(StepKind.Desktop,Operation:new(ActionKind.Click,X:5,Y:9,Space:"client"))],3000,Environment.TickCount64+3000);
            foreach(var (reason,expected) in new[]{
                ("window_never_read",ScreenshotContextReason.WindowNeverRead),
                ("no_screenshot",ScreenshotContextReason.NoScreenshot),
                ("window_resized",ScreenshotContextReason.WindowResized),
                ("capture_failed",ScreenshotContextReason.CaptureFailed),
                ("other_session",ScreenshotContextReason.OtherSession),
                ("ambiguous_window",ScreenshotContextReason.AmbiguousWindow),
                ("future_reason",ScreenshotContextReason.Unspecified)})
            {
                var data=new JsonObject {["code"]="screenshot_context_missing",["effect"]="refused",["reason"]=reason};
                try
                {
                    DriverSession.CheckResult(new JsonObject {["isError"]=true,["structuredContent"]=data});
                    throw new InvalidOperationException();
                }
                catch(DriverError e)
                {
                    Check(e.Failure==Failure.ScreenshotContextMissing && !e.Uncertain && e.ScreenshotReason==expected);
                    var result=ExecutionResult.Interrupted(request,e.Failure,e.Uncertain,e.ScreenshotReason);
                    var receipt=Wire.Decode<ExecutionResult>(Wire.Encode(result));
                    receipt.Match(request);
                    var step=receipt.Steps.Single();
                    Check(step.ScreenshotReason==expected && step.Dispatch==Dispatch.NotSent && step.Status==StepStatus.Failed);
                    Reject(()=>(step with {Error=Failure.ExecutionFailed}).Validate());
                    Reject(()=>(step with {ScreenshotReason=null}).Validate());
                }
            }
        });
        Test("Unknown effects never become a missing screenshot refusal",()=>
        {
            foreach(string code in new[]{"screenshot_context_missing","background_unavailable"})
            {
                var reason=new JsonObject{["code"]=code,["effect"]="unverifiable",["reason"]="other_session"};
                try
                {
                    DriverSession.CheckResult(new JsonObject{["isError"]=true,["structuredContent"]=reason});
                    throw new InvalidOperationException();
                }
                catch(DriverError e){ Check(e.ScreenshotReason==null && e.Uncertain); }
            }
            DriverSession.CheckResult(new JsonObject{["isError"]=false});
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
        Test("change, consecutive image samples and final focus/pointer guard",()=>
        {
            var change=new ImageCondition(ActionKind.WaitChange,3);
            Check(!change.Observe([1]) && !change.Observe([1]) && change.Observe([2]));
            var stable=new ImageCondition(ActionKind.WaitStable,3);
            foreach(byte i in new byte[]{1,1,2,1,1}) Check(!stable.Observe([i]));
            Check(stable.Observe([1]));
            var guarded=click with {WaitForFocus=true,WaitForPointerInside=true};
            Reject(()=>DesktopAdapter.CheckInputConditions(guarded,win with {Focused=true}));
            Reject(()=>DesktopAdapter.CheckInputConditions(guarded,win with {PointerInside=true}));
            DesktopAdapter.CheckInputConditions(guarded,win with {Focused=true,PointerInside=true});
        });
        Test("exact fields combine with state and role, never mistake preview for full text",()=>
        {
            var nodes=new AxTree("t",[
                one with {Id="first",Name="保存",Value="x",States=["focused"]},
                one with {Id="other",Name="保存",Value="y"},
                one with {Id="value",Name="cancel",Value="保存",Enabled=false,Actionable=false},
                one with {Id="cut",Name="保存",NameTruncated=true}]);
            var filter=new ClientCommand(CommandKind.Find,Role:"button",ExactName:"保存",Count:1);
            var first=Wire.Value(Trees.View(nodes,true,filter));
            Check(first.GetProperty("matches").GetInt32()==2 && first.GetProperty("nextOffset").GetInt32()==1);
            var only=Wire.Value(Trees.View(nodes,true,filter with {ExactValue="X",Interactive=true,States=["enabled","focused"]}));
            Check(only.GetProperty("matches").GetInt32()==1);
            var value=Wire.Value(Trees.View(nodes,true,new(CommandKind.Find,ExactValue:"保存",States:["disabled"])));
            Check(value.GetProperty("nodes")[0].GetProperty("id").GetString()=="value");
        });
        Test("retained AX text, bounded path, surrogate-safe slices and password exclusion",()=>
        {
            string longText=new string('中',1023)+"🚀"+new string('文',1100);
            var rows=new JsonArray {
                new JsonObject {["element_index"]=0,["label"]="root"},
                new JsonObject {["parent_index"]=0,["label"]=longText,["value"]=new string('v',20000)},
                new JsonObject {["label"]="secret",["password"]=true,["value"]="secret"},
                new JsonObject {["label"]="partial",["truncated"]=true}
            };
            var parsed=TreeReader.Read(new JsonObject {["elements"]=rows},win).Tree;
            var child=parsed.Nodes[1];
            Check(child.Name==longText && child.ValueTruncated && child.Value?.Length==16384);
            var q=new ClientCommand(CommandKind.Element,Element:child.Id);
            var info=Wire.Value(Elements.Detail(parsed,false,q));
            Check(!info.GetProperty("actionable").GetBoolean() && info.GetProperty("path")[0].GetString()==parsed.Nodes[0].Id);
            Check(info.GetProperty("node").GetProperty("name").GetString()!.Length==1023);
            var read=q with {Field="name",Count=1024};
            var part=Wire.Value(Elements.Detail(parsed,false,read));
            int offset=part.GetProperty("nextOffset").GetInt32();
            Check(offset==1023 && Wire.Value(Elements.Detail(parsed,false,read with {Offset=offset,Count=1})).GetProperty("text").GetString()=="🚀");
            Reject(()=>Elements.Detail(parsed,true,read with {Offset=1024}));
            Reject(()=>Elements.Detail(parsed,true,read with {Element=parsed.Nodes[2].Id}));
            Check(!Wire.Value(parsed).GetRawText().Contains("secret"));
            Check(parsed.Nodes[3].UpstreamTruncated);
            var missing=Wire.Value(Elements.Detail(parsed,true,read with {Element=parsed.Nodes[0].Id,Field="value"}));
            Check(!missing.GetProperty("available").GetBoolean());
        });
        Test("window observations, unavailable geometry and ambiguous readback",()=>
        {
            var op=new ClientStep(ActionKind.Move,X:-1900,Y:40);
            op.Validate();
            Check(Actions.Changed(op,win) && !Actions.Changed(op,win with {Bounds=rect with {X=10}}));
            Check(Actions.Changed(new(ActionKind.Close),null));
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
