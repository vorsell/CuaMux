using CuaMux.Contracts;
using CuaMux.Panel.Core;

namespace CuaMux.CoreTests;

// No WinForms handles, input or live connection.
internal static class PermissionMatrixCases
{
    private static void Verify(bool ok)
    {
        if(!ok) throw new InvalidOperationException("Unexpected permission projection");
    }

    internal static void Run()
    {
        SettingInfo[] fields=[
            new("gui.theme","general",SettingKind.Choice,SettingEffect.Live,"system","system","system",Delegable:true,Category:"appearance"),
            new("gui.startup","general",SettingKind.Choice,SettingEffect.Restart,"off","off","off",Delegable:true,Category:"appearance"),
            new("autoAssign","general",SettingKind.Toggle,SettingEffect.Next,"true","true","true",Category:"identity")];
        string[] keys=["Read","read.gui.theme","apply.gui.theme","save.gui.theme","read.gui.startup","save.gui.startup","read.autoAssign"];
        var doc=new GroupDocument(1,1,[new("a","Review",["read.gui.theme"]),new("b","Work",["Read"])],
            [new("test","Test",["a","b"])],["save.gui.startup"]);
        var panel=new PanelGroups(doc,doc,keys);
        PermissionColumn[] View(string filter="",bool pending=false,bool detail=false,bool profiles=false)=>
            PermissionMatrix.Columns(panel,doc,fields,x=>x,profiles,filter,pending,
                detail?new HashSet<string>{"appearance","identity"}:new HashSet<string>());
        var compact=View();
        Verify(compact.Length==5 && compact.SelectMany(c=>c.Keys).Order().SequenceEqual(keys.Order()));
        var read=compact.Single(x=>x.Id=="appearance:read");
        Verify(read.Mark(["read.gui.theme"])=="1/2" && read.Mark([..read.Keys])=="✓" && read.Mark([])=="—");
        Verify(View(detail:true).SelectMany(x=>x.Keys).Order().SequenceEqual(keys.Order()));
        Verify(View("gui.startup").Select(x=>x.Id).SequenceEqual(["read.gui.startup","save.gui.startup"]));
        Verify(View("autoAssign") is [{Id:"read.autoAssign",Detail:true}]);
        Verify(View("Work",profiles:true) is [{Id:"b"}]);
        Verify(View("missing").Length==0 && View(pending:true).SelectMany(c=>c.Keys).ToHashSet()
            .SetEquals(["apply.gui.theme","save.gui.theme","read.gui.startup","read.autoAssign"]));
        var target=View(pending:true).Single(x=>x.Id==read.Id);
        var edited=GroupEdits.Move(doc,target.Keys,"b");
        Verify(edited.Groups[0].Members.SequenceEqual(["read.gui.theme"]) &&
            edited.Groups[1].Members.SequenceEqual(["Read","read.gui.startup"]) && edited.Disabled.SequenceEqual(doc.Disabled));
        Verify(PermissionMatrix.HeaderLeft(10,210,20,300,40)==90 &&
            PermissionMatrix.HeaderLeft(-80,420,20,300,40)==140 &&
            PermissionMatrix.HeaderLeft(-60,100,30,300,40)==30 &&
            PermissionMatrix.HeaderLeft(120,320,30,200,40)==160);

        var draft=new SettingsDraft();
        var theme=fields[0];
        draft.Read(new(1,fields,"",""));
        draft.Set(theme,"dark");
        draft.ExpectPreference("gui.theme","light");
        draft.Read(new(2,[theme with {Current="light"}],"",""));
        Verify(!draft.Conflict(theme) && draft.Value(theme)=="dark");
        draft.Read(new(3,[theme],"",""));
        Verify(draft.Conflict(theme));
        draft.Set(theme,"dark");
        draft.ExpectPreference("gui.theme","light");
        draft.Read(new(4,[theme with {Saved="light",Current="light"}],"",""));
        Verify(draft.Conflict(theme));
        draft.Clear();
        draft.Read(new(5,[theme],"",""));
        draft.Set(theme,"dark");
        draft.ExpectPreference("gui.theme","light");
        draft.CancelPreference("gui.theme","light");
        draft.Read(new(6,[theme with {Current="light"}],"",""));
        Verify(draft.Conflict(theme));
    }
}
