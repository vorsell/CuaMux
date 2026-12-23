using System.Text.Json;
using CuaMux.Contracts;
using CuaMux.Manager;

namespace CuaMux.ManagerTests;

internal static partial class Suite
{
    private static void GroupUpgradeCases()
    {
        Test("catalog migration across two releases keeps explicit choices and never guesses a split or merge",()=>
        {
            var old=new GroupDocument(1,7,
                [new("alpha","我的分组",["before","partA","x","y"]),new("beta","Other",["partB"])],
                [new("mix","Custom",["alpha","beta"])],["off"]);
            PermissionRelease[] upgrades=[
                new(2,["one","two","larger","blocked","mixed","joined"],["before","off","partA","partB","x","y"],
                    [new("one","before"),new("two","before"),new("blocked","off"),
                     new("mixed","partA","partB"),new("joined","x","y")]),
                new(3,["renamed","PointerColor"],["one"],[new("renamed","one")])];
            string[] ids=["renamed","two","larger","blocked","mixed","joined","PointerColor"];
            var projected=PermissionUpgrade.Project(old,ids,upgrades);
            Check(projected.CatalogVersion==0 && old.Groups[0].Members.Contains("before"));
            Check(projected.Groups[0].Name=="我的分组" && projected.Profiles.Single()==old.Profiles.Single());
            Check(projected.Groups[0].Members.ToHashSet().SetEquals(["two","joined","renamed"]));
            Check(projected.Disabled.SequenceEqual(["blocked"]) && projected.Archived?.Length==7);
            Check(GroupEdits.Pending(projected,ids).ToHashSet().SetEquals(["larger","mixed","PointerColor"]));
            var saved=projected with {CatalogVersion=3};
            Check(JsonElement.DeepEquals(Wire.Value(saved),Wire.Value(PermissionUpgrade.Project(saved,ids,upgrades))));
            Throws<ProtocolException>(()=>PermissionUpgrade.Project(old with {CatalogVersion=4},ids,upgrades),"CATALOG_VERSION");
            return System.Threading.Tasks.Task.CompletedTask;
        });
        Test("50 pending permissions choose custom suggestions, skip, disable or assign without changing live grants",()=>
        {
            string[] keys=Enumerable.Range(1,50).Select(n=>"item"+n).ToArray();
            var defaults=new GroupDocument(1,1,[new("category","Category",keys)],[],[]);
            var before=new GroupDocument(1,2,[new("custom","Mine",["kept"])],[],["blocked"],
                Suggestions:[new("category","custom")]);
            var assigned=GroupEdits.Batch(before,defaults,keys.Take(48),"custom",recommended:true);
            var draft=GroupEdits.Batch(assigned,defaults,[keys[48]],null);
            Check(draft.Groups.Single().Members.Length==49 && before.Groups.Single().Members.Length==1);
            Check(GroupEdits.Pending(draft,keys).SequenceEqual([keys[49]]) && draft.Disabled.SequenceEqual(["blocked",keys[48]]));
            Throws<ProtocolException>(()=>GroupEdits.Batch(draft,defaults,[keys[48]],"custom"),"GROUPS_CHANGED");
            var without=GroupEdits.Remove(draft,"custom",false);
            Check(without.Suggestions?.Length==0 && GroupEdits.Recommend(without,defaults,keys[49])==null);
            Check(GroupEdits.Pending(GroupEdits.Batch(without,defaults,[keys[49]],null,true),keys).SequenceEqual([keys[49]]));
            return System.Threading.Tasks.Task.CompletedTask;
        });
        Test("legacy group file stays untouched on load, cancellation and external edit, commits one catalog revision",()=>
        {
            var store=Storage();
            var path=Path.Combine(Directory.CreateDirectory(Path.Combine(store.Root,"Config")).FullName,"PermissionGroups.local.json");
            const string original="""
                {"schema":1,"revision":9,"groups":[{"id":"custom","name":"保留","members":["Gui","old.key"]}],
                 "profiles":[{"id":"named","name":"首位","members":["custom"]}],"disabled":["Stop"]}
                """;
            File.WriteAllText(path,original);
            var repo=new PermissionGroups(store);
            var draft=repo.Current;
            Check(File.ReadAllText(path)==original && draft.CatalogVersion==0 && draft.Disabled.Single()=="Stop");
            Check(draft.Groups.Single().Members.Single()=="Gui" && draft.Archived?.Single().Key=="old.key");
            Throws<OperationCanceledException>(()=>repo.Commit(draft,_=>throw new OperationCanceledException()));
            Check(File.ReadAllText(path)==original && repo.Current.Revision==9);
            var changed=original.Replace("保留","另一份");
            File.WriteAllText(path,changed);
            Throws<ProtocolException>(()=>repo.Commit(draft),"GROUPS_CHANGED");
            Check(File.ReadAllText(path)==changed);
            File.WriteAllText(path,original);
            repo.Commit(draft with {InitialProfile="named"});
            var reloaded=new PermissionGroups(store).Current;
            Check(reloaded.InitialProfile=="named" && reloaded.CatalogVersion==PermissionUpgrade.Version &&
                reloaded.Revision==10 && reloaded.Groups.Single().Name=="保留" && reloaded.Disabled.Single()=="Stop" &&
                reloaded.Archived?.Single().Group=="custom");
            Check(GroupEdits.Remove(reloaded,"named",true).InitialProfile=="");
            Check(!Directory.EnumerateFiles(Path.GetDirectoryName(path)!,"*.tmp").Any());
            return System.Threading.Tasks.Task.CompletedTask;
        });
        Test("first automatic profile respects opt-out, policy limits, expiry, takeover and disabled grants",async()=>
        {
            var store=Storage();
            var repo=new PermissionGroups(store);
            var current=repo.Current;
            repo.Commit(current with {InitialProfile="first",Profiles=[..current.Profiles,
                new("first","Initial",["observe","review","safety","resume","inspect"])]});
            var policy=new Settings {Management=new(LeaseSeconds:5,InitialReviewer:false,AllowStop:false,AllowResume:false)};
            var clock=new Clock();
            await using(var m=new Coordinator(new Fake(),policy,new Journal(),clock,store:store))
            {
                var a=m.Connect(new("one","test")).Caller;
                var b=m.Connect(new("two","test")).Caller;
                Data(await m.CommandAsync(a,new(CommandKind.Start)));
                Data(await m.CommandAsync(b,new(CommandKind.Start)));
                Check(a.Actor.Automatic && a.Actor.Profile=="first" && !b.Actor.Assigned);
                Check(a.Actor.Access.Rights==(Rights.Read|Rights.Gui) && a.Actor.Items.Any(g=>g.Key=="read.gui.language"));
                var until=a.Actor.Access.Until;
                clock.Add(3000);
                Data(await m.CommandAsync(a,new(CommandKind.Start)));
                Check(a.Actor.Items.All(g=>g.Until==until+3000) && a.Actor.Access.Until==until+3000);
                Code(await m.CommandAsync(b,new(CommandKind.Takeover)),"CONTROL_BUSY");
                clock.Add(5100);
                await m.MaintainAsync();
                Check(!a.Actor.Assigned && !b.Actor.Assigned);
            }
            await using(var m=new Coordinator(new Fake(),policy with {AutoAssign=false},new Journal(),store:store))
            {
                var a=m.Connect(new("one","test")).Caller;
                Data(await m.CommandAsync(a,new(CommandKind.Start)));
                Check(!a.Actor.Assigned);
            }
        });
        Test("grant edits retain absolute deadlines and never replace a working grant on failure",async()=>
        {
            var clock=new Clock();
            await using var m=new Coordinator(new Fake(),new(),new Journal(),clock,store:Storage());
            var admin=m.Connect(new("admin","test")).Caller;
            Data(await m.CommandAsync(admin,new(CommandKind.Start,Gui:GuiMode.Window)));
            int gen=m.PanelPlan().Generation;
            m.AttachPanel(gen,77);
            var a=m.Connect(new("user","test")).Caller;
            async Task<string> Grant(int version,GroupGrant grant)=>(await m.PanelActionAsync(gen,77,
                new(PanelAction.Grant,a.Id,version,GroupVersion:1,Selection:grant),default)).Code;
            Check(await Grant(0,new(null,[new("observe",Seconds:8),new("inspect")]))=="OK");
            var original=a.Actor.Items.First(i=>i.Key=="Read");
            clock.Add(3000);
            var version=a.Actor.Access.Version;
            Check(await Grant(version,new(null,[new("observe",Keep:true),new("runtime")],true))=="CONTROL_BUSY");
            Check(a.Actor.Access.Version==version && a.Actor.Items.Any(i=>i.Group=="inspect"));
            Check(await Grant(version,new(null,[new("observe",Seconds:9)],true))=="ACCESS_CHANGED");
            var edit=new GroupGrant(null,[new("observe",Keep:true),new("sessions",Seconds:60)],true);
            Check(await Grant(version,edit)=="OK");
            Check(a.Actor.Items.Contains(original) && !a.Actor.Items.Any(i=>i.Group=="inspect") &&
                a.Actor.Items.Any(i=>i.Group=="sessions"));
            Check(await Grant(version,edit)=="ACCESS_CHANGED");
            clock.Add(5100);
            await m.MaintainAsync();
            Check(a.Actor.Items.Length==1 && a.Actor.Items[0].Key=="Sessions");
        });
        Test("three clients: expired opt-in rejects a stale preview, unselected grants never expand",async()=>
        {
            var store=Storage();
            var clock=new Clock();
            await using var m=new Coordinator(new Fake(),new(),new Journal(),clock,store:store);
            var admin=m.Connect(new("admin","test")).Caller;
            Data(await m.CommandAsync(admin,new(CommandKind.Start,Gui:GuiMode.Window)));
            int gen=m.PanelPlan().Generation;
            m.AttachPanel(gen,42);
            async Task<string> Act(PanelCommand command)=>(await m.PanelActionAsync(gen,42,command,default)).Code;
            var doc=PermissionGroups.Defaults();
            var clients=new[]{"one","two","three"}.Select(id=>m.Connect(new(id,"test")).Caller).ToArray();
            foreach(var a in clients)
                Check(await Act(new(PanelAction.Grant,a.Id,0,GroupVersion:1,
                    Selection:new("viewer",[new("observe",Seconds:a==clients[1]?2:60)])))=="OK");
            var change=doc with {Profiles=doc.Profiles.Select(x=>x.Id=="viewer"?x with {Members=["observe","maintain"]}:x).ToArray()};
            var choices=clients.Select(c=>new AcceptedChange(c.Id,c.Actor.Access.Version)).ToArray();
            clock.Add(2100);
            Check(await Act(new(PanelAction.SaveGroups,Groups:change,Expand:choices[..2]))=="ACCESS_CHANGED");
            Check(new PermissionGroups(store).Current.Revision==1);
            Check(await Act(new(PanelAction.SaveGroups,Groups:change,Expand:choices[..1]))=="OK");
            Check(clients[0].Actor.Items.Any(i=>i.Key=="save.gui.language") && !clients[1].Actor.Assigned &&
                clients[2].Actor.Items.All(i=>!i.Key.StartsWith("save.")));
        });
    }
}
