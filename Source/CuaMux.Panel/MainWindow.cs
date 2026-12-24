using CuaMux.Panel.Core;
using CuaMux.Contracts;
using Control=System.Windows.Forms.Control;
using System.Runtime.InteropServices;
using static CuaMux.Panel.Labels;

namespace CuaMux.Panel;

internal sealed partial class MainWindow : Form, IMessageFilter
{
    private readonly IPanelConnection client;
    private readonly Tray tray;
    private readonly Icon brand=TrayVisual.Load(TrayStatus.Idle,TrayBadge.None,32);
    private PanelState? latest;
    private PanelRuntime R=>latest!.View.Runtime;
    private Design d=null!;
    private readonly Dictionary<string,PanelButton> buttons=[];
    private readonly Dictionary<string,Control> pages=[];
    private string page="sessions";
    private long revision=-1;
    private bool ending,rebuilding,showPassive,minimized,preferencesOpen;
    private Label environment=null!,planStatus=null!;
    private TableLayoutPanel rail=null!;
    private FormWindowState restoreState=FormWindowState.Normal;
    private Label state=null!,heading=null!,description=null!,feedback=null!;
    private TableLayoutPanel content=null!;
    private ToolStripMenuItem pauseTray=null!,stopTray=null!;
    private string T(string key)=>Labels.Text(key);
    protected override bool ShowWithoutActivation=>showPassive;
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out int pid);

    public MainWindow(IPanelConnection client)
    {
        this.client=client;
        Name="CuaMuxPanel";Text="CuaMux";AccessibleName=Text;
        AutoScaleMode=AutoScaleMode.None;StartPosition=FormStartPosition.CenterScreen;
        Icon=brand;DoubleBuffered=true;KeyPreview=true;
        tray=new(()=>Send(new(PanelAction.Show)),n=>Send(new(PanelAction.Notification,Notice:n)),Presence);
        FormClosing+=(_,e)=>
        {
            if(!ending && e.CloseReason==CloseReason.UserClosing) {e.Cancel=true;Send(new(PanelAction.Hide));}
        };
        // Minimize stays in the taskbar. Only explicit hide/close switches to tray mode.
        Resize+=(_,_)=>
        {
            bool next=WindowState==FormWindowState.Minimized;
            if(next) DismissHelp();
            else restoreState=WindowState;
            if(minimized==next) return;
            minimized=next;
            Presence();
        };
        Activated+=(_,_)=>Presence();
        Deactivate+=(_,_)=>{CancelMaxPress();CancelCapture();DismissHelp();Presence();};
        VisibleChanged+=(_,_)=>{if(!Visible) DismissHelp();};
        DpiChanged+=(_,_)=>RebuildLater();
        SystemColorsChanged+=(_,_)=>RebuildLater();
    }
    public void Start()
    {
        _=Handle;
        _=Task.Run(()=>client.Listen(data=>Post(()=>Apply(data)),()=>Post(End)));
    }
    private void Post(Action call)
    {
        if(!IsDisposed && IsHandleCreated)
            try {BeginInvoke(call);} catch(InvalidOperationException) { }
    }
    private void End()
    {
        if(ending) return;
        ending=true;
        DismissHelp();
        foreach(var owned in OwnedForms) owned.Close();
        tray.Dispose(); Hide();
        Application.ExitThread();
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing && !ending) End();
        base.Dispose(disposing);
        if(disposing) {foreach(var previous in pages.Values) previous.Dispose(); d?.Dispose();hints.Dispose();brand.Dispose();}
    }

    private void RebuildLater()
    {
        if(!rebuilding && latest!=null) Post(()=>{if(!ending) Build();});
    }

    private void Presence()
    {
        if(ending || rebuilding || latest==null) return;
        GetWindowThreadProcessId(GetForegroundWindow(),out int pid);
        _=client.Command(new(PanelAction.Presence,Focused:!minimized && pid==Environment.ProcessId,Visible:Visible && !minimized,
            TrayReady:tray.Ready,Page:page,Notice:revision));
    }

    private async void Send(PanelCommand command)
    {
        if(ending) return;
        string? preference=command.Action!=PanelAction.Preferences?null:
            command.Language!=Language?"gui.language":"gui.theme";
        string? value=preference=="gui.language"?command.Language:command.Theme;
        if(preference!=null) draft.ExpectPreference(preference,value!);
        var result=await client.Command(command);
        if(preference!=null && result!="OK") draft.CancelPreference(preference,value!);
        if(ending || IsDisposed || feedback==null) return;
        feedback.ForeColor=result=="OK"?d.Good:d.Danger;
        feedback.Text=PanelDecisions.Feedback(result,T);
    }

    private void Apply(PanelState update)
    {
        if(ending) return;
        bool rebuild=latest==null || latest.Language!=update.Language || latest.Theme!=update.Theme;
        bool changed=revision!=update.Revision;
        latest=update;
        if(changed) {revision=update.Revision;page=update.Page;}
        if(rebuild) Build();
        else
        {
            if(changed) Go(page);
            Render();
        }
        ShowGuide(update.Guide);
        if(tray.Menu!=null)
            for(int i=1;i<tray.Menu.Items.Count;i++)
                tray.Menu.Items[i].Available=update.Mode!=GuiMode.Off;
        tray.Apply(update,T,n=>_ = client.Command(new(PanelAction.Delivered,Notice:n)));
        if(changed)
        {
            if(update.Mode==GuiMode.Window)
            {
                showPassive=!update.Focus;
                if(minimized && (update.Focus || !Visible)) WindowState=restoreState;
                if(!Visible) Show();
                if(update.Request!=null) tickets.SelectId(update.Request);
                if(update.Focus) SetForegroundWindow(Handle);
            }
            else Hide();
            Presence();
        }
    }

    private PanelButton B(string key,Action action,bool accent=false,bool danger=false,int width=0,Font? font=null)
    {
        var button=d.Button(key,T(key),action,width,accent,danger,font);
        buttons[key]=button;
        return button;
    }
    private void Build()
    {
        CancelCapture();
        DismissHelp();
        rebuilding=true;
        SuspendLayout();
        try
        {
            bool first=d==null;
            var selected=(sessions?.Key,tickets?.Key,actors?.Key);
            var oldSeconds=seconds?.Text;
            var oldMode=scheduleMode?.SelectedIndex??0;
            hints.RemoveAll();
            // Rebuilding must not release queued input implicitly.
            bool oldInput=include?.Checked==true;
            foreach(var control in Controls.Cast<Control>().ToArray()) control.Dispose();
            foreach(var previous in pages.Values) previous.Dispose();
            buttons.Clear();pages.Clear();tray.Menu?.Dispose();
            d?.Dispose();
            Language=latest!.Language;
            d=new(DeviceDpi,latest.Theme);
            d.Style(this);
            ConfigureCaption();
            var work=Screen.FromControl(this).WorkingArea;
            MinimumSize=new(Math.Min(d.U(940),work.Width),Math.Min(d.U(690),work.Height));
            if(first)
            {
                Size=new(Math.Min(d.U(1160),work.Width),Math.Min(d.U(780),work.Height));
                Location=new(work.Left+(work.Width-Width)/2,work.Top+(work.Height-Height)/2);
            }
            var body=d.Row(Rail,-100);
            body.Padding=new(0,d.U(4),d.U(20),0);
            Controls.Add(body);
            BuildHeader();
            body.Controls.Add(Navigation(),0,0);
            content=d.Stack(-100,38);
            content.Padding=new(d.U(6),0,0,0);
            feedback=d.Label("Feedback",T("windowHint"),d.Small,d.Hint);
            feedback.Padding=new(d.U(6),0,d.U(8),0);
            content.Controls.Add(feedback,0,1);
            pages["sessions"]=SessionsPage();
            pages["permissions"]=PermissionsPage();
            pages["runtime"]=RuntimePage();
            pages["settings"]=SettingsPage();
            body.Controls.Add(content,1,0);
            var menu=tray.Menu=new ContextMenuStrip{Name="TrayMenu",Font=d.Normal};
            menu.Items.Add(T("show"),null,(_,_)=>Send(new(PanelAction.Show)));
            menu.Items.Add(T("hide"),null,(_,_)=>Send(new(PanelAction.Hide)));
            menu.Items.Add(new ToolStripSeparator());
            pauseTray=(ToolStripMenuItem)menu.Items.Add(T("pause"),null,(_,_)=>TogglePause(false));
            stopTray=(ToolStripMenuItem)menu.Items.Add(T("emergency"),null,(_,_)=>Send(new(PanelAction.Emergency)));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(T("exit"),null,(_,_)=>Send(new(PanelAction.Exit)));
            menu.Items.Add(T("quit"),null,(_,_)=>Quit());
            Go(page);
            Render();
            if(!first)
            {
                if(selected.Item1!=null) sessions!.SelectId(selected.Item1);
                if(selected.Item2!=null) tickets!.SelectId(selected.Item2);
                if(selected.Item3!=null) actors!.SelectId(selected.Item3);
                scheduleMode!.SelectedIndex=oldMode;
                if(oldSeconds!=null) seconds!.Text=oldSeconds;
                include!.Checked=oldInput;
            }
        }
        finally { ResumeLayout(true);rebuilding=false; }
    }

    private TableLayoutPanel Navigation()
    {
        var nav=rail=d.Stack(41,49,49,49,49,-100,50,144,1,34,25,24);
        nav.Padding=new(d.U(12),0,d.U(8),d.U(16));
        int row=1;
        PanelButton NavItem(string key,Symbol icon,Action action)
        {
            var button=B(key,action);
            button.Dock=DockStyle.Fill;
            button.TextAlign=ContentAlignment.MiddleLeft;
            button.Symbol=icon;
            button.IconOnly=compactRail;
            if(compactRail) hints.SetToolTip(button,T(key));
            button.Padding=new(d.U(9),0,0,0);
            button.Margin=new(0,0,0,d.U(6));
            button.BackColor=d.Canvas;
            button.FlatAppearance.BorderSize=0;
            return button;
        }
        foreach(var (id,icon) in new[]{("sessions",Symbol.Windows),("permissions",Symbol.Shield),("runtime",Symbol.Dashboard),("settings",Symbol.Gear)})
            nav.Controls.Add(NavItem(id,icon,()=>Go(id)),0,row++);
        var settings=d.Stack(23,47,23,47);
        var toggle=d.Button("foldRail",T("foldRail"),null,width:42);
        toggle.IconOnly=true;
        toggle.BackColor=d.Canvas;
        toggle.FlatAppearance.BorderSize=0;
        toggle.Anchor=AnchorStyles.Top|AnchorStyles.Left;
        toggle.Margin=Padding.Empty;
        nav.Controls.Add(toggle,0,0);
        void SetToggle()
        {
            toggle.Name=compactRail?"expandRail":"foldRail";
            toggle.AccessibleName=toggle.Text=T(toggle.Name);
            toggle.Symbol=compactRail?Symbol.ExpandRail:Symbol.FoldRail;
            hints.SetToolTip(toggle,toggle.AccessibleName);
            toggle.Invalidate();
        }
        SetToggle();
        state=d.Label("ManagerState",T("loading"),d.Strong);
        environment=d.Label("ConnectionMode","",d.Small,d.Hint);
        state.Padding=new(d.U(12),0,0,0);
        environment.Padding=new(d.U(14),0,0,0);
        nav.Controls.Add(state,0,9);
        nav.Controls.Add(environment,0,10);
        planStatus=d.Label("PlanStatus","",d.Small,d.Accent);
        planStatus.Padding=environment.Padding;
        nav.Controls.Add(planStatus,0,11);
        var divider=new System.Windows.Forms.Panel{Dock=DockStyle.Fill,BackColor=d.Line,Margin=new(d.U(10),0,d.U(10),0)};
        nav.Controls.Add(divider,0,8);
        settings.Padding=new(d.U(6),0,0,0);
        settings.Controls.Add(d.Label("LanguageLabel",T("language"),d.Small,d.Hint));
        var languages=Labels.Menu(Language);
        int fieldWidth=Language=="zh"?138:154;
        var language=d.Combo("language",fieldWidth,languages.Select(Labels.Name).ToArray(),Labels.Index(languages,Language),
            i=>Send(new(PanelAction.Preferences,Language:languages[i],Theme:latest!.Theme)));
        language.Margin=new(0,d.U(5),0,0);
        hints.SetToolTip(language,Labels.Name(Language));
        settings.Controls.Add(language);
        settings.Controls.Add(d.Label("ThemeLabel",T("theme"),d.Small,d.Hint));
        string[] themes=["system","light","dark"];
        var theme=d.Combo("theme",fieldWidth,themes.Select(T).ToArray(),Array.IndexOf(themes,latest!.Theme),
            i=>Send(new(PanelAction.Preferences,Language:Language,Theme:themes[i])));
        theme.Margin=language.Margin;
        settings.Controls.Add(theme);
        var preferences=NavItem("appearance",Symbol.Sliders,()=>
        {
            if(compactRail) ResizeRail(false,true);
            else Expand(!preferencesOpen);
        });
        preferences.Margin=new(0,d.U(2),0,d.U(6));
        nav.Controls.Add(preferences,0,6);
        nav.Controls.Add(settings,0,7);
        void Expand(bool open)
        {
            preferencesOpen=open;
            buttons["appearance"].Expanded=open;
            buttons["appearance"].Invalidate();
            nav.RowStyles[7].Height=open?d.U(144):0;
            settings.Visible=open;
        }
        // Keep pages, drafts and control handles alive across rail changes.
        void ResizeRail(bool compact,bool open)
        {
            if(nav.Parent is not TableLayoutPanel body) return;
            body.SuspendLayout();
            nav.SuspendLayout();
            try
            {
                compactRail=compact;
                body.ColumnStyles[0].Width=d.U(Rail);
                SetToggle();
                foreach(var key in pages.Keys.Append("appearance"))
                {
                    var b=buttons[key];
                    b.IconOnly=compact;
                    hints.SetToolTip(b,compact?T(key):null);
                    b.Invalidate();
                }
                Expand(open);
                environment.Padding=compact?Padding.Empty:new(d.U(14),0,0,0);
                environment.TextAlign=compact?ContentAlignment.MiddleCenter:ContentAlignment.MiddleLeft;
                arrangeHeader();
                Render();
            }
            finally {nav.ResumeLayout(true);body.ResumeLayout(true);}
        }
        toggle.Click+=(_,_)=>ResizeRail(!compactRail,false);
        Expand(!compactRail && preferencesOpen);
        return nav;
    }

    private void Go(string id)
    {
        CancelCapture();
        if(id!="settings") DismissHelp();
        page=id;
        if(content.GetControlFromPosition(0,0)!=pages[id])
        {
            content.SuspendLayout();
            if(content.GetControlFromPosition(0,0) is {} previous) content.Controls.Remove(previous);
            content.Controls.Add(pages[id],0,0);
            content.ResumeLayout(true);
        }
        heading.Text=T(id);description.Text=T(id+"Text");
        foreach(var key in pages.Keys)
        {
            var b=buttons[key];
            b.BackColor=page==key?d.Current:d.Canvas;
            b.ForeColor=page==key?d.Selected:d.Ink;
            b.Font=page==key?d.Strong:d.ButtonFont;
        }
        Presence();
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
    {
        if(CaptureKey(keyData)) return true;
        if(page=="settings" && keyData is (Keys.Control|Keys.Tab) or (Keys.Control|Keys.Shift|Keys.Tab))
        {
            int direction=keyData.HasFlag(Keys.Shift)?-1:1;
            SwitchTab(Tabs[(Array.IndexOf(Tabs,tab)+direction+Tabs.Length)%Tabs.Length]);
            return true;
        }
        if(keyData==Keys.Escape && helpOpen) {DismissHelp();return true;}
        if(keyData==Keys.Escape) {Send(new(PanelAction.Hide));return true;}
        if(keyData is (Keys.Alt|Keys.D1) or (Keys.Alt|Keys.D2) or (Keys.Alt|Keys.D3) or (Keys.Alt|Keys.D4))
        {
            Go(keyData==(Keys.Alt|Keys.D1)?"sessions":keyData==(Keys.Alt|Keys.D2)?"permissions":
                keyData==(Keys.Alt|Keys.D3)?"runtime":"settings");
            return true;
        }
        return base.ProcessCmdKey(ref msg,keyData);
    }
    private void TogglePause(bool fromSessions)
    {
        bool release=R.Paused && fromSessions && include.Checked;
        include.Checked=false;
        Send(new(R.Paused?PanelAction.Resume:PanelAction.Pause,IncludeInput:release));
    }
    private void ToggleStop()
    {
        if(!R.Stopped) Send(new(PanelAction.Emergency));
        else
        {
            int epoch=R.Epoch;
            if(Confirm("recover")) Send(new(PanelAction.Recover,Epoch:epoch));
        }
    }
    private void Quit(){if(Confirm("quit")) Send(new(PanelAction.Shutdown));}
}
