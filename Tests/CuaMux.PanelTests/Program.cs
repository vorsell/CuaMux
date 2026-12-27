using CuaMux.Panel.Core;
using System.Buffers.Binary;
using CuaMux.Client;
using CuaMux.Contracts;
using CuaMux.Manager;
using CuaMux.Panel;

namespace CuaMux.PanelTests;

// Default checks use no forms or physical devices. Desktop controls are opt-in.
internal static class Program
{
    private static void Check(bool condition,string name)
    {
        if(!condition) throw new InvalidOperationException(name);
    }
    private static readonly PanelRuntime Default=new(true,false,false,false,false,false,false,
        "inactive","inactive",false,false,false,0,false,0,0,60,false,false,true,false);
    private static readonly PanelTicket Review=new("t","a","user","test","Management","Dialog",
        "Pending",1,1,1,1,1,[]);
    private static TrayVisual Visual(PanelRuntime r,params PanelTicket[] tickets)=>
        TrayVisual.From(new([],tickets,[],r),Labels.Text);

    private static void Indicators()
    {
        var ready=Default with {Executor=true};
        Check(Visual(Default).Status==TrayStatus.Standby && Visual(ready).Status==TrayStatus.Idle,"idle");
        Check(Visual(Default with {ElevatedExecutor=true}).Status==TrayStatus.Idle,"elevated");
        var session=new PanelSession("s","a","owner","ctx","app",1,"mock","",1,false,false);
        Check(TrayVisual.From(new([session],[],[],ready),Labels.Text).Status==TrayStatus.Active,"connected");
        var active=ready with {Active=1};
        Check(Visual(active).Status==TrayStatus.Active,"busy");
        Check(Visual(active with {Paused=true}).Status==TrayStatus.Paused,"pause priority");
        Check(Visual(active with {Paused=true,Stopped=true}).Status==TrayStatus.Stopped,"stop priority");
        var broker=ready with {Broker=true};
        Check(Visual(broker,Review with {Mode="TwoStep"},Review with {State="Active"}).Badge==TrayBadge.Broker,"broker");
        Check(Visual(broker,Review).Badge==TrayBadge.Pending,"pending before broker");
        Check(Visual(broker with {StopFault=true}).Badge==TrayBadge.Warning,"stop error");
        Check(Visual(broker with {CheckTarget=true}).Badge==TrayBadge.Warning,"uncertain");
        foreach(string language in new[]{"zh","en"})
        {
            Labels.Language=language;
            var visual=Visual(broker with {Audit=false,Locked=true},Review,Review);
            Check(visual.Badge==TrayBadge.Warning && visual.Tip.Length<128 &&
                visual.Tip.Contains(Labels.Text("broker")) && visual.Tip.Contains(Labels.Text("locked")) &&
                visual.Tip.Contains(string.Format(Labels.Text("pendingTip"),2)),"multiple indicators");
        }
        Check((Tray.BalloonFlags&0x10)!=0,"native sound must be off");
    }
    private static void Images()
    {
        var unique=new HashSet<string>();
        int count=0;
        foreach(var state in Enum.GetValues<TrayStatus>())
        foreach(var badge in Enum.GetValues<TrayBadge>())
        foreach(int size in new[]{16,20,24,28,32,40,48,56,64,80,96,128,256})
        {
            if(size>96 && !(state==TrayStatus.Idle && badge==TrayBadge.None)) continue;
            // The two largest sizes belong to the executable. Icon(Stream, ...) treats the
            // 256px directory sentinel as width zero and picks the 128px image instead.
            using var icon=size<=96 ? TrayVisual.Load(state,badge,size) :
                Icon.ExtractIcon(Path.Combine(AppContext.BaseDirectory,"CuaMux.Panel.exe"),0,size)
                ?? throw new InvalidOperationException("missing application icon");
            using var bitmap=icon.ToBitmap();
            Check(bitmap.Width==size && bitmap.Height==size && bitmap.GetPixel(0,0).A<16 &&
                bitmap.GetPixel(size/2,size/2).A>=250,$"icon {state}/{badge}/{size}");
            if(badge==TrayBadge.Pending)
            {
                var bell=bitmap.GetPixel(size*3/4,size*11/16);
                Check(bell is { R: >=240, G: >=180 and <=225, B: <40 },$"yellow bell {state}/{size}");
            }
            if(size==16)
            {
                // All tiles reach each edge at 100% scaling. Only the corner recedes for the bell.
                Check(bitmap.GetPixel(0,8).A>=128 && bitmap.GetPixel(15,8).A>=128 &&
                    bitmap.GetPixel(8,0).A>=128 && bitmap.GetPixel(8,15).A>=128,
                    $"tray padding {state}/{badge}");
                if(badge==TrayBadge.Pending)
                    Check(bitmap.GetPixel(15,11).A<16 && bitmap.GetPixel(13,15).A<32 &&
                        bitmap.GetPixel(15,13).A>=128 && bitmap.GetPixel(11,15).A>=128 &&
                        bitmap.GetPixel(15,15).A<16,$"bell overhang {state}");
            }
            if(size==32)
            {
                using var ms=new MemoryStream();
                bitmap.Save(ms,System.Drawing.Imaging.ImageFormat.Png);
                Check(unique.Add(Convert.ToBase64String(ms.ToArray())),"repeated icon "+state+badge);
            }
            count++;
        }
        Check(count==222 && unique.Count==20,"missing icon sizes");
        using var client=Icon.ExtractIcon(Path.Combine(AppContext.BaseDirectory,"CuaMux.Client.exe"),0,256);
        Check(client?.Width==256,"client application icon");
    }
    private static void Audio()
    {
        foreach(var (cue,samples) in new[]{(SoundCue.Notification,33516),(SoundCue.EmergencyStop,14112),
            (SoundCue.Resume,35280),(SoundCue.Warning,27783)})
        {
            byte[] b=SoundQueue.Clip(cue);
            int Value(int offset)=>BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(offset));
            Check(b.Length==44+samples*2 && Value(4)==b.Length-8 && Value(40)==samples*2 &&
                b.AsSpan(0,4).SequenceEqual("RIFF"u8) && b.AsSpan(8,8).SequenceEqual("WAVEfmt "u8) &&
                b.AsSpan(36,4).SequenceEqual("data"u8) && Value(20)==0x10001 && Value(24)==44100 &&
                Value(32)==0x100002,"WAV "+cue);
            int peak=0;
            for(int i=44;i<b.Length;i+=2)
                peak=Math.Max(peak,Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(b.AsSpan(i))));
            Check(peak is >1000 and <32767,"clipping or silence "+cue);
        }
    }
    private static async Task Playback()
    {
        var clips=new List<SoundCue>();
        await using(var player=new SoundQueue(()=>false,cue=>
        {
            if(cue==SoundCue.Warning) throw new IOException("synthetic failure");
            clips.Add(cue);
        }))
        {
            player.Post(SoundCue.Notification,true);
            player.Post(SoundCue.Warning,false);
            player.Post(SoundCue.EmergencyStop,false);
            player.Post(SoundCue.Resume,false);
        }
        Check(clips.SequenceEqual([SoundCue.EmergencyStop,SoundCue.Resume]),"quiet or failure handling");
        await using(var normal=new SoundQueue(()=>true,clips.Add))
            normal.Post(SoundCue.Notification,true);
        Check(clips.Count==3 && clips.Last()==SoundCue.Notification,"accepted notification");
        var events=new List<(SoundCue,bool)>();
        await using(var sample=new SoundQueue(()=>false,(cue,preview)=>events.Add((cue,preview))))
            sample.Preview(SoundCue.Notification);
        Check(events.SequenceEqual([(SoundCue.Notification,true)]),"explicit preview is independent of quiet reminders");
        events.Clear();
        await using(var sample=new SoundQueue(()=>true,(cue,preview)=>events.Add((cue,preview))))
        {
            sample.Post(SoundCue.EmergencyStop,false);
            sample.Preview(SoundCue.Resume);
        }
        Check(events.SequenceEqual([(SoundCue.EmergencyStop,false)]),"sample interrupted real stop");
    }
    private static void Schedule()
    {
        foreach(string invalid in new[]{"","2592001","-1","1.5","1e4","60 s","2147483648","1,000"," 2"})
            Check(!ScheduleInput.TrySeconds(invalid,out _),"Invalid delay accepted");
        Check(ScheduleInput.TrySeconds("0",out int immediate) && immediate==0,"Immediate shutdown not available");
        foreach(int delay in new[]{1,3600,2592000})
        {
            Check(ScheduleInput.TrySeconds(delay.ToString(),out int value) && value==delay,"Valid delay rejected");
            foreach(var action in new[]{PanelAction.Plan,PanelAction.Idle})
                new PanelCommand(action,Seconds:value).Validate();
        }
    }
    // Test-Client stages this beside the test client, without a panel, driver or desktop.
    // Reserve the old endpoint and exercise the production mutex and child startup path.
    private static void TestHandoff()
    {
        var root=new DirectoryInfo(Endpoint.Root);
        Check(root.Parent?.Name=="ManagerTests" && Guid.TryParseExact(root.Name,"N",out _) &&
            new DirectoryInfo(AppContext.BaseDirectory).Parent?.Name=="CuaMux.Client" &&
            !Directory.Exists(Path.Combine(root.FullName,"Results","bin","CuaMux.Panel")) &&
            Settings.Load(Endpoint.Config) is {Desktop.Library:null,Sounds.Enabled:false},"isolated fixture required");
        using var retiring=new Server();
        Endpoint.Restart(retiring,14);
    }

    private static void Draft()
    {
        var applied=new SettingInfo("idleSeconds","services",SettingKind.Number,SettingEffect.Live,"60","300","180",null,1,600);
        var restart=new SettingInfo("startupSeconds","general",SettingKind.Number,SettingEffect.Restart,"5","8","8");
        var draft=new SettingsDraft();
        draft.Read(new(1,[applied,restart],"",""));
        Check(draft.Changes(false).Length==0,"Unrelated preferences must not be applied");
        draft.Set(applied,"400");
        draft.Reset("general");
        Check(draft.Changes(true).Length==2 && draft.Changes(false) is [{Value:"400"}],"Restart options applied");
        draft.Read(new(2,[applied with {Saved="400"},restart with {Saved="5"}],"",""));
        Check(draft.Changes(true).Length==0 && draft.Changes(false).Length==1,"Save lost unapplied edits");
        draft.Read(new(3,[applied with {Current="400",Saved="400"},restart with {Saved="5"}],"",""));
        Check(!draft.Edited(applied),"Stale draft after both actions");
        draft.Set(applied,"900"); Check(!draft.Valid(applied),"Invalid time accepted");
        draft.Reset("services"); Check(draft.Value(applied)=="60","Group reset");
        var hotkey=new SettingInfo("emergencyStop.hotkey","stop",SettingKind.Text,SettingEffect.Live,"Ctrl+F10","F8","F8");
        draft.Read(new(4,[hotkey],"",""));
        draft.Set(hotkey,"F12");Check(!draft.Valid(hotkey),"Reserved F12");
        draft.Set(hotkey,"F9");Check(draft.Changes(false) is [{Value:"F9"}],"live chord");
        draft.Clear();Check(!draft.Edited(restart),"Discard");
        Check(MainWindow.Chord(Keys.Control|Keys.F10,false)=="Ctrl+F10" &&
            MainWindow.Chord(Keys.Control|Keys.Shift|Keys.D3,false)=="Ctrl+Shift+3" &&
            MainWindow.Chord(Keys.Escape,true)=="Win+Esc" && MainWindow.Chord(Keys.F12,false)==null &&
            MainWindow.Chord(Keys.A,false)==null && MainWindow.Chord(Keys.F8,false)=="F8","Shortcut grammar");
    }

    private static void Localization()
    {
        var catalog=LanguageFiles.Load(Path.Combine(AppContext.BaseDirectory,"Languages"));
        Check(catalog.Issues.Count==0,string.Join(Environment.NewLine,catalog.Issues));
        var keys=Labels.ResourceKeys("en").ToHashSet();
        Check(catalog.Codes.Contains("zh") && catalog.Codes.Contains("en") &&
            new[]{"languageName","ActorList","SessionList","RequestList","gridExit"}.All(keys.Contains),
            "Missing bundled language or accessibility name");
        using var stream=typeof(Settings).Assembly.GetManifestResourceStream("SettingsCatalog.json")!;
        using var document=System.Text.Json.JsonDocument.Parse(stream);
        foreach(var field in document.RootElement.EnumerateArray())
        {
            string key=field.GetProperty("key").GetString()!;
            foreach(var label in new[]{"opt."+key,"desc."+key,"group."+field.GetProperty("group"),"tab."+field.GetProperty("tab"),"category."+field.GetProperty("category")})
                Check(keys.Contains(label),"Missing label "+label);
        }
        foreach(var action in Enum.GetNames<ActionKind>())
            Check(keys.Contains("rule."+System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(action)),"Missing action "+action);
        var draft=new SettingsDraft();
        var first=new SettingInfo("idleSeconds","services",SettingKind.Number,SettingEffect.Live,"60","60","60",Min:1,Max:2592000,Tab:"general");
        var second=new SettingInfo("batch.maxSteps","batch",SettingKind.Number,SettingEffect.Next,"32","32","32",Min:1,Max:32,Tab:"actions");
        draft.Read(new(1,[first,second],"",""));
        draft.Set(first,"123");
        draft.Set(second,"15");
        draft.Read(new(2,[first with {Saved="456"},second],"",""));
        Check(draft.Conflict(first) && !draft.Conflict(second),"Changed draft silently overwrote an external edit");
        draft.Clear(first.Tab);
        Check(!draft.Edited(first) && draft.Changes(true,second.Tab) is [{Value:"15"}],"Refresh cleared another tab");
        draft.Set(second,"invalid");
        Check(draft.Issue("actions",true)==second && draft.Issue("general",true)==null,"Page-local error");
        var low=first with {Key="elevation.grant.defaultDurationSeconds",Saved="30",Current="30",Max=86400,Tab="approvals"};
        var max=low with {Key="elevation.grant.maxSeconds",Saved="80",Current="40"};
        draft.Read(new(3,[low,max],"",""));
        draft.Set(low,"60");
        Check(draft.Issue("approvals",true)==null && draft.Issue("approvals",false)==low,"Separate live and disk bounds");
        var changed=MainWindow.RuleChanges("""{"close":"direct","stop":"dialog","click":"direct"}""",
            """{"stop":"direct","click":"direct","press":"dialog"}""");
        Check(changed.SequenceEqual([("close","direct","inherit"),("press","inherit","dialog"),("stop","dialog","direct")]),
            "Approval preview identifies adds, removals and replacements");
    }

    [STAThread]
    public static async Task Main(string[] args)
    {
        if(args is ["--ime"] or ["--ime-auto"])
        {
            Environment.ExitCode=Ime.ProbeWindow.Run(args[0]=="--ime-auto");
            return;
        }
        if(args is ["--test-actor-grid"]) {ActorGrid.Run();return;}
        if(args is ["--test-rule-cell"]) {RuleCellCases.Run();return;}
        if(args is ["--test-handoff"]) {TestHandoff();return;}
        Localization(); Console.WriteLine("PASS field coverage, action translations and conflicting tab drafts");
        LanguageCases.Run(); Console.WriteLine("PASS language discovery, keyboard labels, validation and three-level fallback");
        Draft(); Console.WriteLine("PASS staged and saved settings, group reset and shortcut samples");
        Schedule(); Console.WriteLine("PASS scheduled shutdown accepts whole seconds within the panel contract");
        Indicators(); Console.WriteLine("PASS tray status, badge priority, localized details and silent banner");
        Images(); Console.WriteLine("PASS 20 distinct tray icons, 222 sizes decoded without a window");
        Audio(); Console.WriteLine("PASS four embedded PCM cues, durations, peaks and format");
        await Playback(); Console.WriteLine("PASS simulated playback, quiet policy and failure isolation");
        Console.WriteLine("8/8 panel checks passed");
    }
}
