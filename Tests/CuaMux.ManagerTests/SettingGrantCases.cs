using CuaMux.Contracts;
using CuaMux.Manager;
using static CuaMux.Contracts.CommandKind;

namespace CuaMux.ManagerTests;

internal static partial class Suite
{
    private static void SettingGrantCases()
    {
        Test("six categories cover every setting, restart-only and protected writes have no keys",()=>
        {
            var fields=SettingsPolicy.Describe(new(),new());
            var catalog=PermissionGroups.Catalog;
            var counts=fields.CountBy(f=>f.Category).ToDictionary();
            Check(counts.Count==6 && counts["appearance"]==16 && counts["runtime"]==13 &&
                counts["behavior"]==14 && counts["data"]==14 && counts["safety"]==12 && counts["identity"]==23);
            string[] protectedKeys=["autoAssign","management.initialReviewer","management.allowStop","management.allowResume",
                "management.sessionStop","management.sessionResume","requests.management","requests.elevation",
                "desktop.library","identity.resumeMode","identity.revokePrivilegedOnResume"];
            Check(fields.Length==92 && catalog.Length==256 && catalog.Distinct().Count()==catalog.Length);
            foreach(var f in fields)
            {
                bool save=!protectedKeys.Contains(f.Key),apply=save && f.Effect!=SettingEffect.Restart;
                Check(catalog.Contains("read."+f.Key) && SettingsPolicy.CanRead(f.Key) && f.Delegable==save &&
                    catalog.Contains("apply."+f.Key)==apply && catalog.Contains("save."+f.Key)==save &&
                    SettingsPolicy.CanWrite(f.Key,true)==apply && SettingsPolicy.CanWrite(f.Key,false)==save,f.Key);
            }
            Check(!SettingsPolicy.CanRead("bogus") && !SettingsPolicy.CanWrite("bogus",false));
            return System.Threading.Tasks.Task.CompletedTask;
        });
        Test("migration leaves new powers pending and expanded grants use exact scoped indexed entries",()=>
        {
            var initial=PermissionGroups.Defaults();
            string[] added=SettingsPolicy.PermissionIds(2).ToArray();
            Check(added.Length==179 && GroupEdits.Pending(initial,PermissionGroups.Catalog).ToHashSet().SetEquals(added));
            var old=GroupEdits.Move(initial,added,"observe") with {CatalogVersion=1};
            var projected=PermissionUpgrade.Read(old);
            Check(GroupEdits.Pending(projected,PermissionGroups.Catalog).ToHashSet().SetEquals(added));
            var draft=GroupEdits.Batch(projected,initial,added,null,true,PermissionGroups.Catalog);
            Check(GroupEdits.Pending(draft,PermissionGroups.Catalog).Length==0);
            PermissionGroups.Validate(draft);
            var moved=GroupEdits.Move(draft,["read.autoAssign"],"observe");
            Check(moved.Groups.Single(x=>x.Id=="observe").Members.Contains("read.autoAssign"));
            Check(!moved.Groups.Single(x=>x.Id=="inspect").Members.Contains("read.autoAssign"));
            var actor=new Actor("indexed");
            var grant=PermissionGroups.Resolve(draft,new("helper",[new("observe","one",5),new("assist"),new("inspect",Seconds:10)]),100);
            actor.ReplaceItems(grant,"helper");
            Check(actor.HasItem("read.autoAssign",101) && !actor.HasItem("read.autoAssign",10100) &&
                !actor.HasItem("apply.autoAssign",101) && !actor.HasItem("read.autoassign",101));
            Check(actor.Has(Rights.Read,101,"one") && !actor.Has(Rights.Read,101,"other") && !actor.Any(Rights.Read,5100));
            Throws<ProtocolException>(()=>actor.ReplaceItems([grant[0],grant[0]],null),"INVALID_GROUPS");
            Check(actor.HasItem("read.autoAssign",101));
            var shrunk=PermissionGroups.Reconcile(GroupEdits.Move(draft,["read.autoAssign"],null),actor,false,102,draft);
            actor.ReplaceItems(shrunk,"helper");
            Check(!actor.HasItem("read.autoAssign",103) && actor.HasItem("read.desktop.library",103));
            actor.ReplaceItems([],null);
            Check(!actor.HasItem("read.desktop.library",103) && !actor.Any(Rights.Read,103));
            return System.Threading.Tasks.Task.CompletedTask;
        });
        Test("delegated settings use explicit paths, separate verbs and atomic rejection with no reload escalation",async()=>
        {
            var store=Storage();
            await using var m=new Coordinator(new Fake(),new(),new Journal(),store:store);
            var admin=m.Connect(new("admin","test")).Caller;
            var actor=m.Connect(new("limited","test")).Caller;
            Data(await m.CommandAsync(admin,new(Start,Gui:GuiMode.Window)));
            int generation=m.PanelPlan().Generation;
            m.AttachPanel(generation,71);
            async Task<string> Act(PanelCommand q)=>(await m.PanelActionAsync(generation,71,q,default)).Code;
            var doc=PermissionGroups.Defaults();
            doc=doc with {Groups=[..doc.Groups,new("local","Local",[])]};
            doc=GroupEdits.Move(doc,["read.screenshotsDirectory","read.autoAssign","save.startupSeconds",
                "save.idleSeconds","apply.screenshotsDirectory"],"local");
            Check(await Act(new(PanelAction.SaveGroups,Groups:doc))=="OK");
            Check(await Act(new(PanelAction.Grant,actor.Id,0,GroupVersion:2,Selection:new(null,[new("local")])))=="OK");
            var fields=Data(await m.CommandAsync(actor,new(CommandKind.Settings,"read")));
            Check(fields.GetProperty("fields").GetArrayLength()==2);
            var path=Data(await m.CommandAsync(actor,new(CommandKind.Settings,"read",Setting:"screenshotsDirectory")));
            Check(path.GetProperty("fields")[0].GetProperty("current").GetString()=="Screenshots");
            Code(await m.CommandAsync(actor,new(CommandKind.Settings,"read",Setting:"logsDirectory")),"SETTING_DENIED");
            int version=fields.GetProperty("version").GetInt32();
            var edit=new ClientCommand(CommandKind.Settings,"save",Version:version,
                Changes:[new("idleSeconds","125"),new("autoAssign","false")]);
            Code(await m.CommandAsync(actor,edit),"SETTING_DENIED");
            Check(!File.Exists(store.FilePath));
            Code(await m.CommandAsync(actor,edit with {Target="apply",Changes=[new("startupSeconds","17")]}),"SETTING_DENIED");
            Data(await m.CommandAsync(actor,edit with {Target="apply",Changes=[new("screenshotsDirectory","ShotsForTest")]}));
            var applied=Data(await m.CommandAsync(actor,new(CommandKind.Settings,"read",Setting:"screenshotsDirectory")));
            var field=applied.GetProperty("fields")[0];
            Check(field.GetProperty("current").GetString()=="ShotsForTest" && field.GetProperty("saved").GetString()=="Screenshots" &&
                !File.Exists(store.FilePath));
            Data(await m.CommandAsync(actor,edit with {Version=applied.GetProperty("version").GetInt32(),
                Changes=[new("idleSeconds","125"),new("startupSeconds","17")]}));
            Check(store.Load().IdleSeconds==125 && store.Load().StartupSeconds==17);
            Check(await Act(new(PanelAction.Unassign,admin.Id,admin.Actor.Access.Version))=="OK");
            Check(await Act(new(PanelAction.Grant,actor.Id,actor.Actor.Access.Version,GroupVersion:2,
                Selection:new(null,[new("runtime"),new("local",Keep:true)],Adjust:true)))=="OK");
            var sources=Data(await m.CommandAsync(actor,new(Config)));
            Check(sources.GetArrayLength()==2 && sources.EnumerateArray().Single(x=>
                x.GetProperty("key").GetString()=="screenshotsDirectory").GetProperty("redacted").GetBoolean());
            Code(await m.CommandAsync(actor,new(Reload)),"SETTING_DENIED");
            Check(m.ReadPanel().View.Runtime.IdleSeconds!=125);
        });
    }
}
