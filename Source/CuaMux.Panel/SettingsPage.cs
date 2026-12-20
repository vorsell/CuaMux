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
    private Box options=null!;
    private TableLayoutPanel settingsLayout=null!;
    private Label draftSummary=null!,helpText=null!;
    private readonly HashSet<string> expanded=["services"];
    private bool helpOpen,saving,settingsStopped;
    private int renderedVersion=-1;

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
        return settingsLayout;
    }
    // Compose only the scrolling subtree. Double-buffering a form alone does not
    // buffer its child HWNDs when a group changes height.
    private sealed class SettingsViewport : Box
    {
        protected override CreateParams CreateParams
        {
            get
            {
                var value=base.CreateParams;
                value.ExStyle|=0x02000000; // WS_EX_COMPOSITED
                return value;
            }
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
        if(model.Version==renderedVersion)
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
        var groups=draft.Fields.GroupBy(f=>f.Group).ToArray();
        var list=d.Stack(groups.Select(_=>1).ToArray());
        list.Dock=DockStyle.Top;
        list.SuspendLayout();
        for(int i=0;i<groups.Length;i++)
            AddGroup(list,i,groups[i].Key,groups[i].ToArray());
        list.Height=list.RowStyles.Cast<RowStyle>().Sum(r=>(int)r.Height);
        list.ResumeLayout(true);

        options.SuspendLayout();
        foreach(Control old in options.Controls.Cast<Control>().ToArray()) old.Dispose();
        options.Controls.Add(list);
        options.ResumeLayout(true);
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
        var fields=draft.Fields.Where(draft.Edited).ToArray();
        foreach(var (key,button) in groupButtons)
        {
            bool changed=fields.Any(f=>f.Group==key);
            button.Text=T("group."+key)+(changed?"  •":"");
            button.ForeColor=changed?d.Selected:d.Ink;
        }
        var invalid=fields.FirstOrDefault(f=>!draft.Valid(f));
        int save=draft.Changes(true).Length,apply=draft.Changes(false).Length;
        int restart=draft.Fields.Count(f=>f.Effect==SettingEffect.Restart && draft.Value(f)!=f.Current);
        buttons["saveSettings"].Enabled=ready && invalid==null && save>0;
        buttons["applySettings"].Enabled=ready && apply>0 && !fields.Any(f=>f.Effect!=SettingEffect.Restart && !draft.Valid(f));
        buttons["refreshSettings"].Enabled=ready;
        draftSummary.ForeColor=invalid!=null?d.Danger:d.Hint;
        draftSummary.Text=settingsStopped?T("stopSettings"):invalid!=null?T("invalidField")+T("opt."+invalid.Key):
            saving?T("busy"):save+apply+restart==0?T("configLegend"):
            string.Format(T("changeSummary"),apply,save,restart);
    }

    private async void Submit(PanelAction action)
    {
        if(saving || draft.View is not {} view) return;
        bool refresh=action==PanelAction.RefreshSettings;
        bool save=action==PanelAction.SaveSettings;
        var command=refresh?new PanelCommand(action):
            new PanelCommand(action,Version:view.Version,Changes:draft.Changes(save));
        saving=true;
        UpdateDraft();
        var result=await client.Command(command);
        if(ending || IsDisposed) return;
        saving=false;
        if(refresh && result=="OK")
        {
            draft.Clear();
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
