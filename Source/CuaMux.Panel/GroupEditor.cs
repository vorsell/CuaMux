using CuaMux.Panel.Core;
using CuaMux.Contracts;
using Control=System.Windows.Forms.Control;
using EditGroups=CuaMux.Contracts.GroupEdits;

namespace CuaMux.Panel;

internal sealed partial class MainWindow
{
    private GroupDocument? groupDraft;
    private bool groupsDirty,profilesFirst=true,pendingOnly,hideEmpty=true;
    private readonly HashSet<string> expandedCategories=[];
    private string? selectedGroup,selectedProfile;
    private string groupFilter="";
    private int GroupEdits()
    {
        if(!groupsDirty || groupDraft==null || latest?.Groups?.Document is not {} previous) return 0;
        var old=previous.Groups.Concat(previous.Profiles).ToDictionary(x=>x.Id);
        var current=groupDraft.Groups.Concat(groupDraft.Profiles).ToDictionary(x=>x.Id);
        int count=old.Keys.Union(current.Keys).Count(key=>!old.TryGetValue(key,out var a) ||
            !current.TryGetValue(key,out var b) || a.Name!=b.Name || !a.Members.ToHashSet().SetEquals(b.Members));
        if(previous.InitialProfile!=groupDraft.InitialProfile) count++;
        if(!(previous.Suggestions??[]).ToHashSet().SetEquals(groupDraft.Suggestions??[])) count++;
        return count==0 && !previous.Disabled.ToHashSet().SetEquals(groupDraft.Disabled)?1:count;
    }
    private string GroupName(PermissionGroup g)=>g.Name.Length>0?g.Name:T("preset."+g.Id);
    private string PermissionName(string id)
    {
        var name=id.Split('.',2);
        return name.Length==1?T(id):T("opt."+name[1])+" · "+T("cap."+name[0]);
    }

    private bool ReadGroups()
    {
        var doc=latest?.Groups?.Document;
        if(doc==null || groupDraft?.Revision==doc.Revision || groupsDirty) return false;
        groupDraft=doc;
        return true;
    }
    private DataGridView Matrix(string id)
    {
        var table=new DataGridView {Name=id,AccessibleName=T(id),Dock=DockStyle.Fill,BackgroundColor=d.Card,
            AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,MultiSelect=false,
            RowHeadersVisible=false,BorderStyle=BorderStyle.None,GridColor=d.Line,EnableHeadersVisualStyles=false,
            AutoGenerateColumns=false,ColumnHeadersHeight=d.U(35),Font=d.Small,EditMode=DataGridViewEditMode.EditOnEnter,
            CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal,Margin=Padding.Empty};
        table.RowTemplate.Height=d.U(35);
        table.DefaultCellStyle=new(){BackColor=d.Card,ForeColor=d.Ink,SelectionBackColor=d.Current,SelectionForeColor=d.Selected,
            Padding=new(d.U(4),0,d.U(4),0)};
        table.ColumnHeadersDefaultCellStyle=new(table.DefaultCellStyle){BackColor=d.Soft,ForeColor=d.Hint};
        d.StyleScroll(table);
        table.CurrentCellDirtyStateChanged+=(_,_)=>{
            if(table.IsCurrentCellDirty) table.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        return table;
    }

    private Control GroupEditor()
    {
        var panel=latest?.Groups;
        if(panel==null || groupDraft is not {} doc) return d.Label("WaitGroups",T("loading"));
        var layout=d.Stack(48,48,48,-100,34);
        var hint=d.Label("GroupDescription",T(profilesFirst?"profileHint":"groupHint"),d.Small,d.Hint);
        var table=new PermissionGrid(d,profilesFirst,T("GroupTable"),hideEmpty)
            {AccessibleDescription=T(profilesFirst?"profileHint":"groupHint")};
        var candidates=profilesFirst?doc.Profiles:doc.Groups;
        string? selection=profilesFirst?selectedProfile:selectedGroup;
        void SelectItem(string? id)
        {
            selection=id;
            if(profilesFirst) selectedProfile=id;
            else selectedGroup=id;
        }
        PermissionColumn[] columns=[];
        void Redraw()
        {
            if(!ending && !IsDisposed) BeginInvoke(()=>{if(page=="settings" && tab=="groups") BuildGroups();});
        }
        void Changed(GroupDocument next,bool rebuild=true)
        {
            groupDraft=doc=next;
            candidates=profilesFirst?doc.Profiles:doc.Groups;
            groupsDirty=true;
            groupsDirty=GroupEdits()!=0;
            UpdateDraft();
            if(rebuild) Redraw();
        }
        void Show(bool profile)
        {
            profilesFirst=profile;
            groupFilter="";
            Redraw();
        }
        var filter=new TextBox{Name="GroupSearch",AccessibleName=T("groupSearch"),PlaceholderText=T("groupSearch"),
            Text=groupFilter,BackColor=d.Card,ForeColor=d.Ink,Font=d.Normal,Width=d.U(152),Margin=new(0,d.U(9),d.U(8),0)};
        var hide=Choice("hideEmpty",hideEmpty);
        hide.CheckedChanged+=(_,_)=>{hideEmpty=table.HideEmpty=hide.Checked;table.Invalidate();};
        var rename=d.Button("renameGroup",T("renameGroup"),()=>Edit(false));
        var remove=d.Button("deleteGroup",T("deleteGroup"),Remove);
        var reset=d.Button("resetTemplate",T("resetTemplate"),Reset);
        var createButton=d.Button("newGroup",T("newGroup"),()=>Edit(true));
        createButton.Enabled=candidates.Length<64;
        var toolbar=d.Bar(filter,createButton,rename,remove,reset);
        PanelButton? details=null;
        var top=d.Bar(d.Button("ProfilesTab",T("ProfilesTab"),()=>Show(true),accent:profilesFirst),
            d.Button("GroupsTab",T("GroupsTab"),()=>Show(false),accent:!profilesFirst));
        if(!profilesFirst)
        {
            var pending=Choice("pendingOnly",pendingOnly);
            pending.CheckedChanged+=(_,_)=>{pendingOnly=pending.Checked;RefreshMatrix();};
            top.Controls.Add(pending);
        }
        top.Controls.Add(hide);
        layout.Controls.Add(top);
        void Edit(bool create)
        {
            var current=candidates.FirstOrDefault(c=>c.Id==selection);
            if(!create && current==null) return;
            using var dialog=Dialog(create?"newGroup":"renameGroup",154,418);
            var body=d.Stack(30,42,45);
            var name=new TextBox {Name="GroupName",AccessibleName=T("name"),Text=create?"":GroupName(current!),
                MaxLength=64,Dock=DockStyle.Fill,BackColor=d.Card,ForeColor=d.Ink};
            body.Controls.Add(d.Label("GroupNameTitle",T("name")));
            body.Controls.Add(name);
            body.Controls.Add(Actions(dialog,out var ok));
            dialog.Controls.Add(body);
            void ValidateName()=>ok.Enabled=!string.IsNullOrWhiteSpace(name.Text) &&
                !candidates.Any(g=>(create||g.Id!=selection) && string.Equals(GroupName(g),name.Text.Trim(),StringComparison.OrdinalIgnoreCase));
            name.TextChanged+=(_,_)=>ValidateName();
            dialog.AcceptButton=ok;
            dialog.Shown+=(_,_)=>{name.Focus();name.SelectAll();};
            ValidateName();
            if(dialog.ShowDialog(this)!=DialogResult.OK || !ok.Enabled || ending || table.IsDisposed) return;
            var item=create?new PermissionGroup(Protocol.NewId(),name.Text.Trim(),[]):current! with {Name=name.Text.Trim()};
            PermissionGroup[] list=create?[..candidates,item]:candidates.Select(x=>x.Id==selection?item:x).ToArray();
            SelectItem(item.Id);
            Changed(profilesFirst?doc with {Profiles=list}:doc with {Groups=list});
        }
        void Remove()
        {
            if(selection==null || !ConfirmRemoval(doc,selection,profilesFirst)) return;
            var updated=EditGroups.Remove(doc,selection,profilesFirst);
            SelectItem(null);
            Changed(updated);
        }
        void Reset()
        {
            var original=panel.Defaults;
            var templates=profilesFirst?original.Profiles:original.Groups;
            var item=templates.FirstOrDefault(x=>x.Id==selection);
            if(item==null) {hint.Text=T("customGroup");return;}
            if(profilesFirst) Changed(doc with {Profiles=doc.Profiles.Select(g=>g.Id==selection?
                item with {Members=item.Members.Where(k=>doc.Groups.Any(t=>t.Id==k)).ToArray()}:g).ToArray()});
            else
            {
                var old=doc.Groups.Single(x=>x.Id==selection);
                Changed(doc with {Groups=doc.Groups.Select(g=>g.Id==selection?item:g with {Members=g.Members.Except(item.Members).ToArray()}).ToArray(),
                    Disabled=doc.Disabled.Concat(old.Members).Except(item.Members).ToArray()});
            }
        }
        layout.Controls.Add(toolbar);
        if(profilesFirst)
        {
            var initial=d.Row(172,206,-100);
            initial.Controls.Add(d.Label("InitialLabel",T("initialProfile"),d.Small));
            var ids=new string?[]{null,""}.Concat(doc.Profiles.Select(x=>x.Id)).ToArray();
            var choices=new[]{T("legacyPolicy"),T("noAutomatic")}.Concat(doc.Profiles.Select(GroupName)).ToArray();
            initial.Controls.Add(d.Combo("initialProfile",196,choices,Array.IndexOf(ids,doc.InitialProfile),
                i=>Changed(doc with {InitialProfile=ids[i]},false)));
            var notice=d.Label("InitialHint",T("initialHint"),d.Small,d.Hint);
            hints.SetToolTip(notice,T("initialHint"));
            initial.Controls.Add(notice);
            layout.Controls.Add(initial);
        }
        else
        {
            var batch=d.Button("batchPending",T("batchPending"),()=>
            {
                if(BatchPending(doc,panel) is {} result) Changed(result);
            });
            var recommend=d.Button("recommendations",T("recommendations"),()=>
            {
                if(Suggestions(doc,panel.Defaults) is {} result) Changed(result);
            });
            details=d.Button("GroupView",T("expandSettings"),()=>
            {
                if(expandedCategories.Count>0) expandedCategories.Clear();
                else expandedCategories.UnionWith(draft.Fields.Select(f=>f.Category));
                if(filter.Text.Length>0) filter.Clear();
                else RefreshMatrix();
            });
            layout.Controls.Add(d.Bar(batch,recommend,details));
            table.ExpandCategory+=key=>
            {
                if(groupFilter.Trim().Length>0)
                {
                    expandedCategories.Remove(key);
                    filter.Clear();
                    return;
                }
                if(!expandedCategories.Add(key)) expandedCategories.Remove(key);
                RefreshMatrix(key);
            };
        }
        layout.Controls.Add(d.Frame(table));
        layout.Controls.Add(hint);
        bool updating=false;
        void UpdateSelection()
        {
            if(updating || table.Disposing || table.IsDisposed) return;
            SelectItem(table.Selection);
            rename.Enabled=remove.Enabled=candidates.Any(x=>x.Id==selection);
            reset.Enabled=rename.Enabled && (profilesFirst?panel.Defaults.Profiles:panel.Defaults.Groups).Any(x=>x.Id==selection);
        }
        table.CurrentCellChanged+=(_,_)=>UpdateSelection();
        void RefreshMatrix(string? category=null)
        {
            if(table.IsDisposed) return;
            if(details!=null) details.AccessibleName=details.Text=T(expandedCategories.Count>0?"collapseSettings":"expandSettings");
            string? current=table.CurrentCell?.OwningColumn?.Name;
            int scroll=table.HorizontalScrollingOffset,topRow=table.FirstDisplayedScrollingRowIndex;
            updating=true;
            table.SuspendLayout();
            try
            {
                var next=PermissionMatrix.Columns(panel,doc,draft.Fields,T,profilesFirst,groupFilter,pendingOnly,expandedCategories);
                bool rebuild=table.ColumnCount==0 || !next.Select(c=>c.Id).SequenceEqual(columns.Select(c=>c.Id));
                if(rebuild) table.LoadColumns(T(profilesFirst?"ProfilesTab":"GroupsTab"),next);
                columns=next;
                int row=0,count=0;
                void Add(string id,string name,string[] members)
                {
                    var set=members.ToHashSet();
                    // Keep the focused cell and UIA row handles for membership-only edits.
                    if(count==table.RowCount) table.Rows.Add();
                    var entry=table.Rows[count++];
                    entry.Tag=id;
                    if(id==selection) row=entry.Index;
                    if(entry.Cells[0].Value as string!=name)
                        entry.Cells[0].Value=entry.Cells[0].ToolTipText=name;
                    for(int j=0;j<columns.Length;j++)
                    {
                        var cell=entry.Cells[j+1];
                        string mark=columns[j].Mark(set);
                        if(cell.Value as string==mark) continue;
                        cell.Value=mark;
                        cell.ToolTipText=name+" · "+columns[j].Title+" · "+mark;
                    }
                }
                foreach(var item in candidates) Add(item.Id,GroupName(item),item.Members);
                if(!profilesFirst)
                {
                    Add("disabled",T("disabledGroup"),doc.Disabled);
                    var pending=EditGroups.Pending(doc,panel.Catalog);
                    if(pending.Length>0) Add(":pending",T("pendingOnly"),pending);
                    hint.Text=T("pendingOnly")+"  "+pending.Length+"     "+T("groupHint");
                }
                while(table.RowCount>count) table.Rows.RemoveAt(table.RowCount-1);
                if(!rebuild && category==null) return;
                int index=Array.FindIndex(columns,c=>category!=null?c.Category==category:c.Id==current)+1;
                if(table.RowCount>0 && table.CurrentCellAddress!=new Point(index,row)) table.CurrentCell=table[index,row];
                if(topRow>=0 && topRow<table.RowCount) table.FirstDisplayedScrollingRowIndex=topRow;
                if(index>0 && category!=null) table.FirstDisplayedScrollingColumnIndex=index;
                else if(scroll>0) table.HorizontalScrollingOffset=Math.Min(scroll,
                    Math.Max(0,table.Columns.GetColumnsWidth(DataGridViewElementStates.Visible)-table.ClientSize.Width));
            }
            finally
            {
                table.ResumeLayout(true);
                updating=false;
                UpdateSelection();
            }
        }
        void Toggle(int row,int column)
        {
            if(row<0 || column<1 || !table.Enabled || updating) return;
            string id=(string)table.Rows[row].Tag!;
            var col=columns[column-1];
            if(profilesFirst)
            {
                Changed(doc with {Profiles=doc.Profiles.Select(p=>p.Id!=id?p:p with {
                    Members=p.Members.Contains(col.Id)?p.Members.Where(k=>k!=col.Id).ToArray():[..p.Members,col.Id]}).ToArray()},false);
            }
            else
            {
                if(id==":pending"){hint.Text=T("pendingHelp");return;}
                bool complete=table[column,row].Value as string=="✓";
                string? target=id=="disabled" || complete?null:id;
                if(target==null && id=="disabled" && complete) return;
                var moved=doc.Groups.Where(g=>g.Id!=target && g.Id!=id && g.Members.Intersect(col.Keys).Any()).ToArray();
                if(moved.Length>0 && !Confirm("movePermission",col.Title+"  × "+col.Keys.Length+"\n"+
                    string.Join(", ",moved.Select(GroupName))+"  →  "+(target==null?T("disabledGroup"):GroupName(doc.Groups.Single(g=>g.Id==target)))))
                    return;
                Changed(EditGroups.Move(doc,col.Keys,target),false);
            }
            RefreshMatrix();
        }
        table.Rename+=()=>Edit(false);
        table.Activate+=Toggle;
        filter.TextChanged+=(_,_)=>{groupFilter=filter.Text;RefreshMatrix();};
        RefreshMatrix();
        return layout;
    }
}
