using CuaMux.Contracts;
using EditGroups=CuaMux.Contracts.GroupEdits;

namespace CuaMux.Panel;

internal sealed partial class MainWindow
{
    private string InitialName(GroupDocument doc)=>doc.InitialProfile switch
    {
        null=>T("legacyPolicy"), ""=>T("noAutomatic"),
        var id=>GroupName(doc.Profiles.Single(x=>x.Id==id))
    };

    private bool ConfirmRemoval(GroupDocument doc,string id,bool profile)
    {
        var target=(profile?doc.Profiles:doc.Groups).Single(g=>g.Id==id);
        using var dialog=Dialog("deleteGroup",370);
        var body=d.Stack(56,-100,48);
        dialog.Controls.Add(body);
        body.Controls.Add(d.Label("RemovalQuestion",GroupName(target)+"  ·  "+T("deleteGroupAsk")));
        var impact=ImpactList("RemovalImpact","deleteGroup");
        if(profile && doc.InitialProfile==id) impact.Items.Add(T("initialProfile")+" → "+T("noAutomatic"));
        if(!profile)
        {
            foreach(var linked in doc.Profiles.Where(p=>p.Members.Contains(id)))
                impact.Items.Add(T("ProfilesTab")+" · "+GroupName(linked));
            foreach(var link in (doc.Suggestions??[]).Where(s=>s.Group==id))
                impact.Items.Add(T("recommendations")+" · "+T("preset."+link.Category));
            foreach(var key in target.Members) impact.Items.Add("− "+PermissionName(key));
        }
        foreach(var actor in latest!.View.Actors.Where(a=>profile?a.Profile==id:
            a.Items?.Any(x=>x.Group==id)==true || a.Items==null && a.Rights.Intersect(target.Members).Any()))
            impact.Items.Add(actor.Name+" · "+actor.Id[..8]);
        body.Controls.Add(impact);
        body.Controls.Add(Actions(dialog,out _));
        dialog.Shown+=(_,_)=>((Button)dialog.CancelButton!).Focus();
        return dialog.ShowDialog(this)==DialogResult.OK && !ending;
    }

    private ListBox ImpactList(string id,string label)=>new(){Name=id,AccessibleName=T(label),
        BackColor=d.Card,ForeColor=d.Ink,Dock=DockStyle.Fill,HorizontalScrollbar=true,
        IntegralHeight=false,BorderStyle=BorderStyle.None};

    private GroupDocument? BatchPending(GroupDocument doc,PanelGroups panel)
    {
        var defaults=panel.Defaults;
        var pending=EditGroups.Pending(doc,panel.Catalog);
        if(pending.Length==0){feedback.Text=T("noPending");return null;}
        using var dialog=Dialog("batchPending",492,724);
        var body=d.Stack(52,44,-100,48,46);
        dialog.Controls.Add(body);
        body.Controls.Add(d.Label("BatchHint",T("batchHint"),d.Small));
        var table=Matrix("PendingTable");
        table.Columns.Add(new DataGridViewCheckBoxColumn{Name="selected",HeaderText=T("select"),Width=d.U(64)});
        table.Columns.Add(new DataGridViewTextBoxColumn{Name="item",HeaderText=T("permission"),ReadOnly=true,
            AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill});
        table.Columns.Add(new DataGridViewTextBoxColumn{Name="target",HeaderText=T("recommended"),ReadOnly=true,Width=d.U(160)});
        table.Columns.Add(new DataGridViewTextBoxColumn{Name="affected",HeaderText=T("affected"),ReadOnly=true,Width=d.U(112)});
        foreach(DataGridViewColumn column in table.Columns) column.SortMode=DataGridViewColumnSortMode.NotSortable;
        var all=Choice("selectAll");
        all.CheckedChanged+=(_,_)=>{
            foreach(DataGridViewRow row in table.Rows) row.Cells[0].Value=all.Checked;
        };
        body.Controls.Add(d.Bar(all));
        body.Controls.Add(d.Frame(table));
        foreach(var key in pending)
        {
            var row=table.Rows[table.Rows.Add(false,PermissionName(key),"","")];
            row.Tag=key;
            int split=key.IndexOf('.');
            row.Cells[1].ToolTipText=split<0?key:T("desc."+key[(split+1)..])+" · "+key;
        }
        // Counts show possible recipients only. The final preview still requires explicit opt-in.
        var targets=doc.Groups;
        void Project(int index)
        {
            var after=EditGroups.Batch(doc,defaults,pending,index<2?null:targets[index-2].Id,index==0,panel.Catalog);
            var counts=latest!.View.Actors.Where(a=>a.Items is {Length:>0})
                .SelectMany(a=>GrantedItem.Project(after,a.Items!,a.Profile,true,doc))
                .CountBy(item=>item.Key).ToDictionary();
            foreach(DataGridViewRow row in table.Rows)
            {
                string key=(string)row.Tag!;
                var recommended=EditGroups.Recommend(doc,defaults,key);
                row.Cells[2].Value=recommended==null?"—":GroupName(targets.Single(g=>g.Id==recommended));
                row.Cells[3].Value=counts.GetValueOrDefault(key);
            }
        }
        var destination=d.Combo("batchDestination",306,[T("useSuggestions"),T("disabledGroup"),..targets.Select(GroupName)],0,Project);
        Project(0);
        body.Controls.Add(d.Bar(destination));
        body.Controls.Add(Actions(dialog,out var ok));
        void Check()=>ok.Enabled=table.Rows.Cast<DataGridViewRow>().Any(r=>r.Cells[0].Value is true);
        table.CellValueChanged+=(_,_)=>Check();
        Check();
        dialog.Shown+=(_,_)=>((Button)dialog.CancelButton!).Focus();
        if(dialog.ShowDialog(this)!=DialogResult.OK || ending || !table.EndEdit()) return null;
        var selected=table.Rows.Cast<DataGridViewRow>().Where(r=>r.Cells[0].Value is true).Select(r=>(string)r.Tag!);
        int i=destination.SelectedIndex;
        return EditGroups.Batch(doc,defaults,selected,i<2?null:targets[i-2].Id,i==0,panel.Catalog);
    }

    private GroupDocument? Suggestions(GroupDocument doc,GroupDocument defaults)
    {
        using var dialog=Dialog("recommendations",460);
        var body=d.Stack(48,-100,46);
        dialog.Controls.Add(body);
        body.Controls.Add(d.Label("RecommendHint",T("recommendHint"),d.Small));
        var list=new FlowLayoutPanel {Dock=DockStyle.Fill,AutoScroll=true,WrapContents=false,FlowDirection=FlowDirection.TopDown};
        var choices=new List<(string Id,ComboBox Box)>();
        foreach(var category in defaults.Groups)
        {
            var row=d.Row(215,280);
            row.Dock=DockStyle.None;
            row.Size=new(d.U(503),d.U(44));
            string title=GroupName(category);
            var current=doc.Suggestions?.FirstOrDefault(s=>s.Category==category.Id);
            var combo=d.Combo("suggest."+category.Id,267,[T("useDefault"),..doc.Groups.Select(GroupName)],
                Array.FindIndex(doc.Groups,x=>x.Id==current?.Group)+1,_=>{});
            combo.AccessibleName=title;
            row.Controls.Add(d.Label("Category."+category.Id,title));
            row.Controls.Add(combo);
            list.Controls.Add(row);
            choices.Add((category.Id,combo));
        }
        body.Controls.Add(list);
        body.Controls.Add(Actions(dialog,out _));
        dialog.Shown+=(_,_)=>((Button)dialog.CancelButton!).Focus();
        if(dialog.ShowDialog(this)!=DialogResult.OK || ending) return null;
        var result=choices.Where(x=>x.Box.SelectedIndex>0)
            .Select(x=>new GroupSuggestion(x.Id,doc.Groups[x.Box.SelectedIndex-1].Id)).ToArray();
        return doc with {Suggestions=result.Length==0?null:result};
    }
}
