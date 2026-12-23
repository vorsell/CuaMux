using CuaMux.Contracts;

namespace CuaMux.Panel;

internal sealed partial class MainWindow
{
    private async Task SubmitGroups()
    {
        if(groupDraft is not {} draftDoc || latest?.Groups is not {} panel)return;
        var old=panel.Document;
        if(old.Revision!=draftDoc.Revision) {feedback.Text=T("settingsConflict");return;}
        using var dialog=Dialog("previewGroups",422,680);
        var body=d.Stack(60,-1,-1,46);
        dialog.Controls.Add(body);
        body.Controls.Add(d.Label("ExpansionHint",T("expansionHint"),d.Small));
        var changes=new List<string>();
        if(old.CatalogVersion<panel.Defaults.CatalogVersion)
        {
            changes.Add(T("catalogUpgrade")+"  "+old.CatalogVersion+" → "+panel.Defaults.CatalogVersion);
            foreach(var item in old.Archived??[]) changes.Add(T("archived")+" · "+item.Key+" · "+(item.Group??T("disabledGroup")));
        }
        if(old.InitialProfile!=draftDoc.InitialProfile)
            changes.Add(T("initialProfile")+"   "+InitialName(old)+" → "+InitialName(draftDoc));
        foreach(var rule in (old.Suggestions??[]).Except(draftDoc.Suggestions??[]))
            changes.Add("− "+T("recommended")+" · "+T("preset."+rule.Category)+" → "+GroupName(old.Groups.Single(g=>g.Id==rule.Group)));
        foreach(var rule in (draftDoc.Suggestions??[]).Except(old.Suggestions??[]))
            changes.Add("+ "+T("recommended")+" · "+T("preset."+rule.Category)+" → "+GroupName(draftDoc.Groups.Single(g=>g.Id==rule.Group)));
        foreach(var original in old.Groups.Concat(old.Profiles))
        {
            var current=draftDoc.Groups.Concat(draftDoc.Profiles).SingleOrDefault(g=>g.Id==original.Id);
            if(current==null) changes.Add("− "+GroupName(original));
            else if(current.Name!=original.Name) changes.Add(GroupName(original)+" → "+GroupName(current));
        }
        foreach(var added in draftDoc.Groups.Where(g=>!old.Groups.Any(b=>b.Id==g.Id)))
            changes.Add("+ "+GroupName(added));
        foreach(var key in panel.Catalog)
        {
            var from=old.Groups.FirstOrDefault(g=>g.Members.Contains(key));
            var to=draftDoc.Groups.FirstOrDefault(g=>g.Members.Contains(key));
            if(from?.Id!=to?.Id || old.Disabled.Contains(key)!=draftDoc.Disabled.Contains(key))
                changes.Add(PermissionName(key)+"    "+
                    (from==null?T(old.Disabled.Contains(key)?"disabledGroup":"pendingOnly"):GroupName(from))+" → "+
                    (to==null?T(draftDoc.Disabled.Contains(key)?"disabledGroup":"pendingOnly"):GroupName(to)));
        }
        foreach(var p in draftDoc.Profiles) changes.Add(GroupName(p)+"  →  "+string.Join(", ",
            draftDoc.Groups.Where(g=>p.Members.Contains(g.Id)).Select(GroupName)));
        var enabled=draftDoc.Groups.SelectMany(g=>g.Members).ToHashSet();
        foreach(var active in latest.View.Actors.Where(a=>a.Items==null))
            foreach(var right in active.Rights.Where(r=>!enabled.Contains(r)))
                changes.Add(active.Name+" · "+active.Id[..8]+"   −"+PermissionName(right));
        var preview=ImpactList("GroupImpact","previewGroups");
        preview.Items.AddRange(changes.ToArray());
        body.Controls.Add(preview);
        var list=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false};
        body.Controls.Add(list);
        var check=new List<(PanelActor Actor,CheckBox Box)>();
        foreach(var actor in latest.View.Actors.Where(a=>a.Items?.Length>0))
        {
            var current=actor.Items!;
            var possible=GrantedItem.Project(draftDoc,current,actor.Profile,true,old);
            var keys=possible.Select(x=>x.Key).ToHashSet();
            foreach(var item in possible)
            {
                var original=current.SingleOrDefault(x=>x.Key==item.Key);
                if(original!=null && original.Session==item.Session && original.Until==item.Until) continue;
                string until=item.Until==long.MaxValue?T("unlimited"):
                    DateTimeOffset.FromUnixTimeMilliseconds(item.Until).ToLocalTime().ToString("g");
                preview.Items.Add(actor.Name+" · "+actor.Id[..8]+"   "+PermissionName(item.Key)+"   "+
                    (item.Session??T("global"))+"   "+until);
            }
            var lost=current.Where(x=>!keys.Contains(x.Key)).Select(x=>"−"+PermissionName(x.Key));
            var added=keys.Except(current.Select(x=>x.Key)).Select(x=>"+"+PermissionName(x)).ToArray();
            if(!lost.Any() && added.Length==0)continue;
            var choice=Choice("expand."+actor.Id);
            choice.AccessibleName=choice.Text=actor.Name+" · "+actor.Id[..8]+"   "+string.Join("  ",lost.Concat(added));
            choice.Enabled=added.Length>0;
            list.Controls.Add(choice);
            check.Add((actor,choice));
        }
        body.Controls.Add(Actions(dialog,out _));
        dialog.Shown+=(_,_)=>((Button)dialog.CancelButton!).Focus();
        if(dialog.ShowDialog(this)!=DialogResult.OK || ending) return;
        var expand=check.Where(x=>x.Box.Checked).Select(x=>new AcceptedChange(x.Actor.Id,x.Actor.Version)).ToArray();
        saving=true;
        UpdateDraft();
        string result=await client.Command(new(PanelAction.SaveGroups,Groups:draftDoc,Expand:expand));
        if(ending || IsDisposed)return;
        saving=false;
        if(result=="OK")
        {
            groupsDirty=false;
            groupDraft=draftDoc with { Revision=draftDoc.Revision+1,CatalogVersion=panel.Defaults.CatalogVersion };
            if(page=="settings" && tab=="groups") BuildGroups();
        }
        feedback.Text=result switch {
            "OK"=>T("saved"),"CONTROL_BUSY"=>T("groupBusy"),"ACCESS_CHANGED"=>T("groupExpired"),
            "GROUPS_CHANGED"=>T("settingsConflict"),_=>T("failed")+" · "+result};
        feedback.ForeColor=result=="OK"?d.Good:d.Danger;
        UpdateDraft();
    }

    private void Grant()
    {
        if(Actor is not {} actor || latest?.Groups?.Document is not {} doc) return;
        var existing=actor.Items??[];
        bool adjust=existing.Length!=0;
        using var dialog=Dialog(adjust?"adjustGrant":"grant",524,742);
        var body=d.Stack(32,28,48,-100,53,46);
        dialog.Controls.Add(body);
        body.Controls.Add(d.Label("ActorName",actor.Name+"  ·  "+actor.Id,d.Strong));
        body.Controls.Add(d.Label("TrustHint",T(adjust?"keepHint":"trustTip"),d.Small,d.Hint));
        var sessions=latest.View.Sessions;
        var choices=new[]{T("global")}.Concat(sessions.Select(s=>s.Owner+" / "+s.Context+" · "+s.Id[..8])).ToArray();
        var table=Matrix("GrantTable");
        table.Columns.Add(new DataGridViewCheckBoxColumn{Name="selected",HeaderText=T("select"),Width=d.U(55)});
        table.Columns.Add(new DataGridViewTextBoxColumn{Name="group",HeaderText=T("GroupsTab"),ReadOnly=true,Width=d.U(124)});
        table.Columns.Add(new DataGridViewComboBoxColumn{Name="scope",HeaderText=T("scope"),DataSource=choices,
            FlatStyle=FlatStyle.Flat,Width=d.U(164)});
        table.Columns.Add(new DataGridViewTextBoxColumn{Name="duration",HeaderText=T("grantSeconds"),Width=d.U(114)});
        table.Columns.Add(new DataGridViewTextBoxColumn{Name="members",HeaderText=T("permission"),
            ReadOnly=true,AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill});
        foreach(DataGridViewColumn column in table.Columns) column.SortMode=DataGridViewColumnSortMode.NotSortable;
        foreach(var group in doc.Groups)
        {
            var retained=existing.Where(i=>i.Group==group.Id).ToArray();
            bool keep=retained.Length>0;
            var scope=keep?retained[0].Session:null;
            int index=scope==null?0:Array.FindIndex(sessions,s=>s.Id==scope)+1;
            if(scope!=null && index==0)return;
            var names=keep?retained.Select(i=>i.Key):group.Members;
            string deadline=keep?LeftTime(retained.Min(i=>i.Until)):"1800";
            var row=table.Rows[table.Rows.Add(keep,GroupName(group),choices[index],deadline,
                string.Join(" · ",names.Select(PermissionName)))];
            row.Tag=group.Id;
            row.Cells[2].ReadOnly=keep || group.Members.Any(GrantedItem.Global);
            row.Cells[3].ReadOnly=keep;
            if(keep)
            {
                row.Cells[3].ToolTipText=string.Join("\n",retained.Select(x=>PermissionName(x.Key)+" · "+
                    (x.Until==long.MaxValue?T("unlimited"):DateTimeOffset.FromUnixTimeMilliseconds(x.Until).ToLocalTime().ToString("g"))));
            }
        }
        var messages=d.Label("Conflict",T("grantTip"),d.Small,d.Hint);
        var bar=Actions(dialog,out var ok);
        string? profile=null;
        var selected=new List<GroupScope>();
        void ValidateSelection()
        {
            selected.Clear();
            var errors=new List<string>();
            foreach(DataGridViewRow row in table.Rows)
            {
                if(row.Cells[0].Value is not true) continue;
                if(row.Cells[3].ReadOnly)
                {
                    selected.Add(new((string)row.Tag!,Keep:true));
                    continue;
                }
                int index=Array.IndexOf(choices,(string?)row.Cells[2].Value);
                if(index<0 || !int.TryParse(row.Cells[3].Value?.ToString(),out int seconds) || seconds is <0 or >2592000)
                {errors.Add(T("badCombination"));continue;}
                string? scope=index==0?null:sessions[index-1].Id;
                var group=doc.Groups.Single(g=>g.Id==(string)row.Tag!);
                if(group.Members.Length==0)errors.Add(T("emptyGroup"));
                foreach(var key in group.Members)
                    if(key=="Runtime" && latest!.View.Actors.Any(a=>a.Id!=actor.Id && a.Rights.Contains(key)) ||
                        key=="Sessions" && R.Exclusive && latest!.View.Actors.Any(a=>a.Id!=actor.Id && a.Rights.Contains(key) &&
                            (scope==null || a.Session==null || a.Session==scope))) errors.Add(T("inUse")+" "+T(key));
                selected.Add(new(group.Id,scope,seconds==0?null:seconds));
            }
            ok.Enabled=errors.Count==0 && selected.Count>0;
            messages.Text=errors.Count>0?string.Join(" · ",errors):T("grantTip");
        }
        var profiles=doc.Profiles;
        void Select(int index)
        {
            profile=profiles.ElementAtOrDefault(index)?.Id;
            foreach(DataGridViewRow row in table.Rows)
            {
                if(profile!=null) row.Cells[0].Value=profiles[index].Members.Contains((string)row.Tag!);
                row.Cells[0].ReadOnly=profile!=null;
            }
            ValidateSelection();
        }
        int start=adjust?Array.FindIndex(profiles,p=>p.Id==actor.Profile &&
            p.Members.ToHashSet().SetEquals(existing.Select(i=>i.Group))):0;
        if(start<0) start=profiles.Length;
        var selector=d.Combo("profileChoice",238,[..profiles.Select(GroupName),T("customGroups")],start,Select);
        body.Controls.Add(d.Bar(selector,d.Button("chooseGroups",T("customGroups"),()=>
            {selector.SelectedIndex=profiles.Length;Select(profiles.Length);}),
            d.Button("copyScope",T("copyScope"),()=>
            {
                if(table.CurrentRow is not {} source || source.Cells[3].ReadOnly)return;
                foreach(DataGridViewRow row in table.Rows)
                {
                    if(row.Cells[3].ReadOnly)continue;
                    if(!row.Cells[2].ReadOnly) row.Cells[2].Value=source.Cells[2].Value;
                    row.Cells[3].Value=source.Cells[3].Value;
                }
            })));
        body.Controls.Add(d.Frame(table));
        body.Controls.Add(messages);
        body.Controls.Add(bar);
        table.CellValueChanged+=(_,_)=>ValidateSelection();
        Select(start);
        dialog.Shown+=(_,_)=>((Button)dialog.CancelButton!).Focus();
        if(dialog.ShowDialog(this)==DialogResult.OK && !ending)
        {
            table.EndEdit();
            ValidateSelection();
            if(ok.Enabled) Send(new(PanelAction.Grant,actor.Id,actor.Version,GroupVersion:doc.Revision,
                Selection:new(profile,selected.ToArray(),Adjust:adjust)));
        }
        Presence();
    }
}
