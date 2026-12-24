using System.Text.Json;
using CuaMux.Contracts;
using CuaMux.Manager;

namespace CuaMux.ManagerTests;

internal static partial class Suite
{
    private static SettingsStore Storage()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../ManagerTests",Protocol.NewId()));
        return new(root,"Synthetic");
    }

    private static void SettingsCases()
    {
        Test("settings catalog covers every serialized option and round-trips the defaults",()=>
        {
            var schema=SettingsPolicy.Describe(new(),new());
            static IEnumerable<string> Keys(JsonElement value,string prefix="")
            {
                foreach(var p in value.EnumerateObject())
                    if(p.Value.ValueKind==JsonValueKind.Object)
                    {
                        foreach(var k in Keys(p.Value,prefix+p.Name+".")) yield return k;
                    }
                    else yield return prefix+p.Name;
            }
            var example=Wire.Value(new Settings {Desktop=new(Library:Path.GetFullPath("example.dll"))});
            Check(Keys(example).Order().SequenceEqual(schema.Select(x=>x.Key).Order()));
            var large=new Settings { Results=new(CacheSeconds:86400,CacheMiB:512) };
            var effective=SettingsPolicy.Reload(new(),large,out bool restart);
            Check(!restart && effective.Results==large.Results);
            Check(SettingsStore.Document(new(),true).Contains("\"library\": null"));
            var same=SettingsPolicy.Patch(new(),schema.Select(x=>new SettingEdit(x.Key,x.Default)),false);
            Check(JsonElement.DeepEquals(Wire.Value(same),Wire.Value(new Settings())));
            Check(SettingsStore.Document(same).Trim()=="{}");
            return System.Threading.Tasks.Task.CompletedTask;
        });
        Test("language tags flow through settings and panel without becoming file paths",()=>
        {
            var next=SettingsPolicy.Patch(new(),[new("gui.language","fr-ca")],true);
            Check(next.Gui.Language=="fr-ca");
            Check(SettingsPolicy.Reload(new(),next,out bool restart).Gui.Language=="fr-ca" && !restart);
            new PanelCommand(PanelAction.Preferences,Language:"zh-Hant-TW",Theme:"system").Validate();
            foreach(string bad in new[]{"../en","en.json","C:/en","", "fr--ca","zh ", "fr/CA"})
            {
                Throws<ProtocolException>(()=>new PanelCommand(PanelAction.Preferences,Language:bad,Theme:"dark").Validate());
                Throws<ProtocolException>(()=>SettingsPolicy.Patch(new(),[new("gui.language",bad)],false),"INVALID_SETTING");
                Throws<ProtocolException>(()=>new Settings {Gui=new(Language:bad)}.Validate(),"INVALID_CONFIG");
            }
            return System.Threading.Tasks.Task.CompletedTask;
        });
        Test("replace retries only transient Windows errors, with revalidation and a hard limit",()=>
        {
            var store=new SettingsStore(AppContext.BaseDirectory,"mock",CuaMux.Platform.Windows.WindowsProcesses.IsTransientReplace);
            int calls=0;
            IOException Busy()=>new("synthetic",unchecked((int)0x80070497));
            store.ReplaceWithRetry(()=>{ if(++calls==1) throw Busy(); });
            Check(calls==2);
            calls=0;
            Throws<ProtocolException>(()=>store.ReplaceWithRetry(()=>
            {
                if(++calls==1) throw Busy();
                throw new ProtocolException("CONFIG_CHANGED");
            }),"CONFIG_CHANGED");
            Check(calls==2);
            calls=0;
            Throws<IOException>(()=>store.ReplaceWithRetry(()=>{calls++;throw Busy();}));
            Check(calls==4);
            calls=0;
            Throws<IOException>(()=>store.ReplaceWithRetry(()=>{calls++;throw new IOException("other");}));
            Check(calls==1);
            return System.Threading.Tasks.Task.CompletedTask;
        });
        Test("sparse atomic settings save, reset, external edits and invalid paths",()=>
        {
            var store=Storage();
            var defaults=store.Load();
            Check(!File.Exists(store.FilePath));
            var next=defaults with {Gui=new(Theme:"dark"),IdleSeconds=410};
            store.Save(defaults,next);
            var text=File.ReadAllText(store.FilePath);
            Check(!text.Contains("startup") && !text.Contains("language") && text.Contains("dark"));
            var reset=next with {Gui=new()};
            store.Save(next,reset);
            Check(!File.ReadAllText(store.FilePath).Contains("gui") && store.Load().IdleSeconds==410);
            Throws<ProtocolException>(()=>store.Save(defaults,next),"CONFIG_CHANGED");
            Check(store.Load().IdleSeconds==410);
            File.WriteAllText(store.FilePath,"{");
            Throws<ProtocolException>(()=>store.Save(reset,defaults),"INVALID_JSON");
            Check(File.ReadAllText(store.FilePath)=="{" &&
                !Directory.EnumerateFiles(Path.GetDirectoryName(store.FilePath)!,"*.tmp").Any());
            Check(store.Logs(defaults)==Path.Combine(store.Root,"Logs","Synthetic"));
            Check(store.Screenshots(defaults)==Path.Combine(store.Root,"Screenshots"));
            Check(store.Screenshots(defaults with {ScreenshotsDirectory=store.Root})==store.Root);
            Throws<ProtocolException>(()=>(defaults with {LogsDirectory="x*"}).Validate(),"INVALID_PATH");
            return System.Threading.Tasks.Task.CompletedTask;
        });
        Test("panel save and live apply are independent, versioned, scoped and resettable",async ()=>
        {
            var store=Storage();
            var clock=new Clock();
            await using var m=new Coordinator(new Fake(),new(),new Journal(),clock,store:store);
            var a=m.Connect(new("test","main")).Caller;
            Data(await m.CommandAsync(a,new(CommandKind.Start,Gui:GuiMode.Window)));
            int gen=m.PanelPlan().Generation;
            m.AttachPanel(gen,20);
            await m.PanelActionAsync(gen,20,new(PanelAction.Presence,Page:"settings",Visible:true,
                Notice:m.ReadPanel().Revision),default);
            PanelSettings View()=>m.ReadPanel().Settings!;
            SettingInfo Row(string name)=>View().Fields.Single(x=>x.Key==name);
            async Task<string> Edit(PanelAction action,params SettingEdit[] edits)=>
                (await m.PanelActionAsync(gen,20,new(action,Version:View().Version,Changes:edits),default)).Code;
            int old=View().Version;
            var save=PanelAction.SaveSettings;
            var apply=PanelAction.ApplySettings;
            Check(await Edit(apply,new("idleSeconds","500"),new("emergencyStop.hotkey","F8"))=="OK");
            Check(Row("idleSeconds") is {Current:"500",Saved:"60"} && !File.Exists(store.FilePath));
            Check(Row("emergencyStop.hotkey") is {Current:"F8",Saved:"Ctrl+F10",Effect:SettingEffect.Live});
            Check(m.ReadPanel().View.Runtime is {StopHotkey:"F8",Simulated:true,Hook:false});
            Check(await Edit(save,new("idleSeconds","300"),new("emergencyStop.hotkey","F9"),new("startupSeconds","7"))=="OK");
            Check(Row("idleSeconds") is {Current:"500",Saved:"300"} && store.Load().IdleSeconds==300);
            string saved=File.ReadAllText(store.FilePath);
            Check(await Edit(apply,new SettingEdit("sounds.enabled","false"))=="OK");
            Check(Row("idleSeconds").Current=="500" && File.ReadAllText(store.FilePath)==saved);
            Check(await Edit(apply,new SettingEdit("startupSeconds","7"))=="RESTART_REQUIRED");
            Check(await Edit(apply,new SettingEdit("unknown","true"))=="UNKNOWN_SETTING");
            Check(await Edit(apply,new("idleSeconds","600"),new("queue.maxTotal","0"))=="INVALID_SETTING");
            Check(Row("idleSeconds").Current=="500");
            Check((await m.PanelActionAsync(gen,20,new(save,Version:old,Changes:[new("idleSeconds","5")]),default)).Code=="CONFIG_CHANGED");
            Check((await m.PanelActionAsync(gen,21,new(apply,Version:View().Version,Changes:[new("idleSeconds","7")]),default)).Code=="STALE_PANEL");
            var reload=Data(await m.CommandAsync(a,new(CommandKind.Reload)));
            Check(reload.GetProperty("restartRequired").GetBoolean() && Row("idleSeconds").Current=="300");
            Check(Row("emergencyStop.hotkey") is {Current:"F9",Saved:"F9"});
            Check(await Edit(save,new SettingEdit("idleSeconds","60"))=="OK");
            Check(!File.ReadAllText(store.FilePath).Contains("idleSeconds") && Row("idleSeconds").Current=="300");
        });
        Test("panel previews never raise an event, enable sounds or mutate the draft",async ()=>
        {
            var played=new List<SoundCue>();
            await using var m=new Coordinator(new Fake(),new(){Sounds=new(Enabled:false)},new Journal())
                { PreviewSound=played.Add };
            var user=m.Connect(new("local","test")).Caller;
            Data(await m.CommandAsync(user,new(CommandKind.Start,Gui:GuiMode.Window)));
            int gen=m.PanelPlan().Generation;
            m.AttachPanel(gen,20);
            var snapshot=m.ReadPanel();
            foreach(string id in new[]{"notification","emergencyStop","resume","warning"})
                Check((await m.PanelActionAsync(gen,20,new(PanelAction.PreviewSound,Id:id),default)).Code=="OK");
            Check((await m.PanelActionAsync(gen,21,new(PanelAction.PreviewSound,Id:"warning"),default)).Code=="STALE_PANEL");
            Check(played.SequenceEqual(Enum.GetValues<SoundCue>()));
            var view=m.ReadPanel();
            Check(view.Settings==snapshot.Settings && !view.View.Runtime.Stopped && view.View.Tickets.Length==0);
        });
        Test("idle exit, worker standby and one-shot shutdown have independent deadlines",async ()=>
        {
            await using var h=new Host(new(){IdleSeconds=10,ExecutorIdleSeconds=2});
            Data(await h.Run(h.A,new(CommandKind.Windows)));
            await h.Tick(2000);
            Check(h.Worker.Generation==null && !h.Manager.Exiting.IsCompleted);
            await h.Tick(8000);
            Check(h.Manager.Exiting.IsCompleted);
            var life=new Lifecycle(0);
            var settings=new Settings{ExecutorIdleSeconds=0,IdleSeconds=1};
            Disposition Tick(int time,bool busy=false)=>life.Evaluate(time,settings,busy,false,false,false,true);
            life.Plan(new(CommandKind.Stop,IdleSeconds:3),0);
            Check(Tick(2000)==Disposition.None && life.IdleDeadline==3000);
            Check(Tick(2100,true)==Disposition.None && life.IdleDeadline==null);
            Check(Tick(2500)==Disposition.None && life.IdleDeadline==5500);
            Check(Tick(5499)==Disposition.None && Tick(5500)==Disposition.Exit);
            life=new Lifecycle(0){Pinned=true};
            Check(Tick(900000)==Disposition.None);
        });
        Test("broker bootstrap keeps boot settings across save and rejects a foreign scope",()=>
        {
            var scope=new Scope("a","b");
            var config=new BrokerStartup(Path.GetFullPath("fixture.dll"),new(true,"Ctrl+F10"));
            var packet=Wire.Decode<BrokerProfile>(Wire.Encode(new BrokerProfile(scope,config)));
            Check(packet.Verify(scope)==config);
            Throws<ProtocolException>(()=>packet.Verify(new("a","c")),"WRONG_PEER");
            Throws<ProtocolException>(()=>new BrokerProfile(scope,new("relative",new())).Verify(scope),"BROKER_CONFIG");
            return System.Threading.Tasks.Task.CompletedTask;
        });
    }
}
