using CuaMux.Contracts;
using CuaMux.Manager;
using CuaMux.Panel.Core;

namespace CuaMux.ManagerTests;

internal static partial class Suite
{
    // Use only synthetic defaults. Compare IDs and membership, not translations.
    private static void ExportPanelFixture(string path)
    {
        var panel=new PermissionGroups(null).View;
        var fields=SettingsPolicy.Describe(new(),new());
        var doc=panel.Document;
        var all=fields.Select(x=>x.Category).ToHashSet();
        object Project(bool expand=false,string term="",bool pending=false,bool profiles=false) =>
            PermissionMatrix.Columns(panel,doc,fields,x=>x,profiles,term,pending,expand?all:new HashSet<string>())
                .Select(c=>new {c.Id,c.Keys,marks=doc.Groups.Select(g=>c.Mark([..g.Members])).ToArray()}).ToArray();
        var payload=new {settings=new PanelSettings(1,fields,"",""),groups=panel,
            compact=Project(),detail=Project(true),pending=Project(pending:true),theme=Project(term:"gui.theme"),
            profiles=Project(profiles:true),batch=GroupEdits.Batch(doc,panel.Defaults,
                GroupEdits.Pending(doc,panel.Catalog),null,true,panel.Catalog)};
        File.WriteAllBytes(path,Wire.Encode(payload));
    }
}
