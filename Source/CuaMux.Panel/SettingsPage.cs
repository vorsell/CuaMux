using CuaMux.Panel.Core;
using CuaMux.Contracts;
using Control=System.Windows.Forms.Control;
using Box=System.Windows.Forms.Panel;
using static CuaMux.Panel.Labels;

namespace CuaMux.Panel;

internal sealed partial class MainWindow
{
    private readonly SettingsDraft draft=new();
    private readonly Dictionary<string,PanelButton> groupButtons=[];
    private readonly Dictionary<string,Action> describe=[];
    private SettingsViewport options=null!;
    private TableLayoutPanel settingsLayout=null!;
    private Label draftSummary=null!,helpText=null!;
    private readonly HashSet<string> expanded=["services"];
    private bool helpOpen,saving,settingsStopped;
    private int renderedVersion=-1;
    private static readonly string[] Tabs=["general","sessions","actions","approvals","groups","alerts","storage"];
    private string tab="general";
    private string? lastGuide;
    private readonly Dictionary<string,PanelButton> tabs=[];
    private readonly Dictionary<string,int> positions=[];
    private IEnumerable<SettingInfo> CurrentFields=>draft.Fields.Where(x=>x.Tab==tab);

    private void SwitchTab(string next,SettingInfo? target=null)
    {
        if(saving || draft.View==null) return;
        DismissHelp();
        positions[tab]=-options.AutoScrollPosition.Y;
        tab=next;
        target??=draft.Issue(tab,true)??draft.Issue(tab,false);
        if(target!=null) expanded.Add(target.Group);
        BuildGroups();
        options.AutoScrollPosition=new Point(0,positions.GetValueOrDefault(next));
        if(target!=null && options.Controls.Find("setting."+target.Key,true).FirstOrDefault() is {} editor)
        {
            options.ScrollControlIntoView(editor);
            if(editor.Focus() || editor.SelectNextControl(null,true,true,true,true)) return;
        }
        tabs[next].Focus();
    }

    private void ShowGuide(PanelGuide? guide)
    {
        if(guide==null || lastGuide==guide.Id || page!=guide.Page || saving) return;
        if(guide.Setting is {} key)
        {
            var field=draft.Fields.FirstOrDefault(x=>x.Key==key);
            if(field==null) return;
            SwitchTab(field.Tab,field);
        }
        else buttons[page].Focus();
        lastGuide=guide.Id;
        feedback.Text=T("guided");
    }

    private Control SettingsPage()
    {
        renderedVersion=-1;
        groupButtons.Clear();describe.Clear();
        settingsLayout=d.Stack(-100,1,54);
        options=new SettingsViewport { Name="SettingsGroups",Dock=DockStyle.Fill,AutoScroll=true,Margin=Padding.Empty };
        d.StyleScroll(options);
        settingsLayout.Controls.Add(options,0,0);
        helpText=d.Label("SettingsHelp",T("configHelp"),d.Small,d.Hint);
        helpText.Padding=new(d.U(8),0,d.U(6),0);
        settingsLayout.Controls.Add(helpText,0,1);
        var info=B("moreSettings",()=>ShowHelp(!helpOpen),width:38);
        IconButton(info,Symbol.Info);
        var reload=B("refreshSettings",()=>Submit(PanelAction.RefreshSettings));
        var apply=B("applySettings",()=>Submit(PanelAction.ApplySettings),accent:true);
        var save=B("saveSettings",()=>Submit(PanelAction.SaveSettings));
        foreach(var button in new[]{reload,apply,save})
            hints.SetToolTip(button,T(button.Name+"Hint"));
        draftSummary=d.Label("SettingsSummary",T("loading"),d.Small,d.Hint);
        draftSummary.Padding=new(d.U(8),0,0,0);
        settingsLayout.Controls.Add(Toolbar(draftSummary,info,reload,apply,save),0,2);
        ShowHelp(false);
        options.Enabled=false;
        foreach(var b in new[]{reload,apply,save}) b.Enabled=false;
        var body=d.Stack(50,-100);
        var strip=d.Row(-10,-12,-11,-13,-14,-14,-10);
        strip.Name="SettingsTabs";
        tabs.Clear();
        for(int i=0;i<Tabs.Length;i++)
        {
            var id=Tabs[i];
            var button=tabs[id]=d.Button("tab."+id,T("tab."+id),()=>SwitchTab(id),font:d.Small);
            button.Margin=new(0,0,d.U(4),d.U(10));
            button.Dock=DockStyle.Fill;
            strip.Controls.Add(button,i,0);
        }
        body.Controls.Add(strip);
        body.Controls.Add(settingsLayout);
        return body;
    }
    // Buffer the collapsible settings, but keep WS_EX_COMPOSITED away from the
    // double-buffered permission grid. Combining them can cause continuous painting.
    private sealed class SettingsViewport : Box
    {
        private bool composite;

        protected override CreateParams CreateParams
        {
            get
            {
                var value=base.CreateParams;
                if(composite) value.ExStyle|=0x02000000; // WS_EX_COMPOSITED
                return value;
            }
        }

        public void SetContent(Control child,bool compose)
        {
            SuspendLayout();
            try
            {
                foreach(Control old in Controls.Cast<Control>().ToArray()) old.Dispose();
                if(composite!=compose)
                {
                    composite=compose;
                    if(IsHandleCreated) UpdateStyles();
                }
                Controls.Add(child);
            }
            finally { ResumeLayout(true); }
        }
    }
    private void IconButton(PanelButton b,Symbol symbol)
    {
        b.Symbol=symbol;
        b.IconOnly=!SystemInformation.HighContrast;
        if(!b.IconOnly) { b.Width=d.U(100); b.Font=d.Small; }
        hints.SetToolTip(b,b.Text);
    }
    private void ShowHelp(bool open)
    {
        if(open!=helpOpen)
        {
            helpOpen=open;
            if(open) Application.AddMessageFilter(this);
            else Application.RemoveMessageFilter(this);
        }
        settingsLayout.SuspendLayout();
        settingsLayout.RowStyles[1].Height=open?d.U(Language=="zh"?94:112):0;
        helpText.Visible=open;
        settingsLayout.ResumeLayout(true);
    }
    private void DismissHelp()
    {
        if(helpOpen) ShowHelp(false);
    }

    // Only monitor this UI thread while the help is open. Deactivate handles other apps.
    // Leave the original click intact so its target still receives it.
    bool IMessageFilter.PreFilterMessage(ref Message m)
    {
        const int left=0x201,right=0x204,middle=0x207,extra=0x20B;
        const int ncLeft=0xA1,ncRight=0xA4,ncMiddle=0xA7,ncExtra=0xAB;
        if(helpOpen && m.Msg is left or right or middle or extra or ncLeft or ncRight or ncMiddle or ncExtra &&
            m.HWnd!=helpText.Handle && m.HWnd!=buttons["moreSettings"].Handle)
            DismissHelp();
        return false;
    }
    private void RenderSettings(PanelSettings? model)
    {
        if(model==null || page!="settings") return;
        bool rolesUpdated=ReadGroups();
        if(model.Version==renderedVersion && !rolesUpdated)
        {
            if(settingsStopped!=R.Stopped) UpdateDraft();
            return;
        }
        draft.Read(model);
        renderedVersion=model.Version;
        BuildGroups();
    }

    private void BuildGroups()
    {
        CancelCapture();
        int offset=-options.AutoScrollPosition.Y;
        groupButtons.Clear();describe.Clear();
        buttons.Remove("recordHotkey");
        if(tab=="groups")
        {
            options.SetContent(GroupEditor(),compose:false);
            UpdateDraft();
            return;
        }
        var groups=CurrentFields.GroupBy(f=>f.Group).ToArray();
        var list=d.Stack(groups.Select(_=>1).ToArray());
        list.Dock=DockStyle.Top;
        list.SuspendLayout();
        for(int i=0;i<groups.Length;i++)
            AddGroup(list,i,groups[i].Key,groups[i].ToArray());
        list.Height=list.RowStyles.Cast<RowStyle>().Sum(r=>(int)r.Height);
        list.ResumeLayout(true);

        options.SetContent(list,compose:true);
        options.AutoScrollPosition=new Point(0,offset);
        UpdateDraft();
    }

    // Measure once per settings version. A disclosure click changes only its row.
    // Keep editors alive across collapses, including their focus order and pending text.
    private void AddGroup(TableLayoutPanel list,int index,string group,SettingInfo[] fields)
    {
        int[] heights=fields.Select(RowHeight).ToArray();
        int closed=d.U(52)+2*d.U(1),opened=closed+heights.Sum(d.U)+d.U(8)+(group=="feedback"?d.U(SoundRowHeight):0);
        var content=d.Stack(52,-100);
        var header=d.Row(-100,10,0);
        var card=Sheet(content);
        card.Margin=new(0,0,d.U(5),d.U(10));
        TableLayoutPanel? body=null;
        string id="group."+group;
        var button=groupButtons[group]=d.Button(id,T(id),()=>Change(!expanded.Contains(group)),font:d.Section);
        button.Dock=DockStyle.Fill;
        button.TextAlign=ContentAlignment.MiddleLeft;
        button.FlatAppearance.BorderSize=0;
        var reset=d.Button("reset."+group,T("resetGroup"),()=>Change(true,resetDraft:true),width:36);
        IconButton(reset,Symbol.Reset);
        reset.Anchor=AnchorStyles.Right;
        reset.Margin=Padding.Empty;
        reset.FlatAppearance.BorderSize=0;
        hints.SetToolTip(reset,T("resetHint"));
        header.Controls.Add(button,0,0);
        header.Controls.Add(reset,2,0);
        content.Controls.Add(header,0,0);
        SetOpen(expanded.Contains(group));
        list.Controls.Add(card,0,index);

        void SetOpen(bool open)
        {
            if(open && body==null)
            {
                body=GroupEditors(group,fields,heights);
                content.Controls.Add(body,0,1);
            }
            if(body!=null) body.Visible=open;
            var title=groupButtons[group];
            title.Expanded=open;
            title.Invalidate();
            list.RowStyles[index].Height=(open?opened:closed)+card.Margin.Vertical;
        }

        void Change(bool open,bool resetDraft=false)
        {
            CancelCapture();
            int offset=-options.AutoScrollPosition.Y;
            options.SuspendLayout();
            list.SuspendLayout();
            content.SuspendLayout();
            try
            {
                if(resetDraft)
                {
                    draft.Reset(group);
                    body?.Dispose();
                    body=null;
                    feedback.ForeColor=d.Hint;feedback.Text=T("resetHint");
                }
                if(open) expanded.Add(group);
                else expanded.Remove(group);
                SetOpen(open);
                list.Height=list.RowStyles.Cast<RowStyle>().Sum(r=>(int)r.Height);
                if(open)
                {
                    int top=list.RowStyles.Cast<RowStyle>().Take(index).Sum(r=>(int)r.Height);
                    // Show the body without moving the header when it already fits.
                    offset=Math.Clamp(top+opened-options.ClientSize.Height,Math.Min(top,offset),top);
                }
                UpdateDraft();
            }
            finally
            {
                content.ResumeLayout(true);
                list.ResumeLayout(true);
                options.ResumeLayout(true);
            }
            groupButtons[group].Focus();
            options.AutoScrollPosition=new Point(0,offset);
        }
    }

    private void UpdateDraft()
    {
        settingsStopped=R.Stopped;
        options.Enabled=!saving && draft.View!=null;
        bool ready=options.Enabled && !settingsStopped;
        if(buttons.TryGetValue("recordHotkey",out var record)) record.Enabled=ready;
        foreach(var refresh in describe.Values) refresh();
        foreach(var (key,button) in tabs)
        {
            int count=key=="groups"?GroupEdits():draft.Fields.Count(f=>f.Tab==key && draft.Edited(f));
            var issue=draft.Issue(key,true)??draft.Issue(key,false);
            string problem=issue==null?"":T("invalidField")+T("opt."+issue.Key);
            button.Text=T("tab."+key)+"  "+count+(issue==null?"":" !");
            hints.SetToolTip(button,problem);
            button.AccessibleName=T("tab."+key)+" · "+(count==0?T("unchanged"):Labels.Format(T,"notSaved",count))+
                (key==tab?" · "+T("selectedTab"):"")+(issue==null?"":" · "+problem);
            button.BackColor=key==tab?d.Current:d.Card;
            button.ForeColor=issue!=null?d.Danger:key==tab?d.Selected:d.Ink;
            button.Enabled=!saving;
        }
        if(tab=="groups")
        {
            bool upgrade=latest?.Groups is {} panel && panel.Document.CatalogVersion<panel.Defaults.CatalogVersion;
            buttons["saveSettings"].Enabled=ready && (groupsDirty || upgrade);
            buttons["applySettings"].Enabled=false;
            buttons["refreshSettings"].Enabled=ready;
            draftSummary.Text=T(upgrade?"catalogUpgrade":"groupSaveHint");
            return;
        }
        var fields=CurrentFields.Where(draft.Edited).ToArray();
        foreach(var (key,button) in groupButtons)
        {
            bool changed=fields.Any(f=>f.Group==key);
            button.Text=T("group."+key)+(changed?"  •":"");
            button.ForeColor=changed?d.Selected:d.Ink;
        }
        bool conflict=fields.Any(draft.Conflict);
        ready &= !conflict;
        var saveIssue=draft.Issue(tab,true);
        var applyIssue=draft.Issue(tab,false);
        var invalid=saveIssue??applyIssue;
        int save=draft.Changes(true,tab).Length,apply=draft.Changes(false,tab).Length;
        int restart=CurrentFields.Count(f=>f.Effect==SettingEffect.Restart && draft.Value(f)!=f.Current);
        buttons["saveSettings"].Enabled=ready && saveIssue==null && save>0;
        buttons["applySettings"].Enabled=ready && apply>0 && applyIssue==null;
        buttons["refreshSettings"].Enabled=ready;
        draftSummary.ForeColor=conflict || invalid!=null?d.Danger:d.Hint;
        draftSummary.Text=settingsStopped?T("stopSettings"):conflict?T("settingsConflict"):invalid!=null?T("invalidField")+T("opt."+invalid.Key):
            saving?T("busy"):save+apply+restart==0?T("configLegend"):
            Labels.Format(T,"changeSummary",apply,save,restart);
    }

    private async void Submit(PanelAction action)
    {
        if(saving || draft.View is not {} view) return;
        bool refresh=action==PanelAction.RefreshSettings;
        bool save=action==PanelAction.SaveSettings;
        if(tab=="groups")
        {
            if(refresh) {groupsDirty=false;groupDraft=null;ReadGroups();BuildGroups();UpdateDraft();}
            else if(save) await SubmitGroups();
            return;
        }
        var command=refresh?new PanelCommand(action):
            new PanelCommand(action,Version:view.Version,Changes:draft.Changes(save,tab));
        if(!refresh && !ReviewRules(command.Changes!,save)) return;
        saving=true;
        UpdateDraft();
        var result=await client.Command(command);
        if(ending || IsDisposed) return;
        saving=false;
        if(refresh && result=="OK")
        {
            draft.Clear(tab);
            BuildGroups();
        }
        UpdateDraft();
        feedback.ForeColor=result=="OK"?d.Good:d.Danger;
        feedback.Text=result switch {
            "OK"=>T(refresh?"refreshed":save?"saved":"applied"),
            "CONFIG_CHANGED"=>T("settingsConflict"),
            "INVALID_HOTKEY"=>T("keyError"),
            "LISTENER_BUSY" or "HOTKEY_CONFLICT"=>T("keyConflict"),
            "HOTKEY_HELD"=>T("keyHeld"),
            "LISTENER_LOST"=>T("keyLost"),
            "INVALID_CONFIG" or "INVALID_SETTING"=>T("badCombination"),
            _=>T("failed")+"  ·  "+result
        };
    }
}
