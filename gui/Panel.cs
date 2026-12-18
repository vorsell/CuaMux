using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using Row = System.Collections.Generic.Dictionary<string,object>;

sealed partial class PanelForm : Form {
    readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
    readonly StreamReader input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
    readonly StreamWriter output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
    readonly NotifyIcon tray = new NotifyIcon();
    readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill, Name = "pages" };
    readonly Label status = new Label { AutoSize = true, Margin = new Padding(8,10,8,4) };
    readonly Label feedback = new Label { Dock = DockStyle.Bottom, Height = 32, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Padding = new Padding(10,0,0,0) };
    readonly Dictionary<string,Row> words;
    readonly List<Action> labels = new List<Action>();
    Row state = new Row();
    string lang, question, requested;
    bool closing, closeToTray, minimizeToTray, dark;
    Button language;
    readonly List<ButtonBase> actions = new List<ButtonBase>();
    bool paintQueued;

    [STAThread]
    static void Main() {
        // csc targets the .NET Framework 4.x runtime. Opt in to current
        // WinForms UI Automation providers before constructing any controls.
        foreach (var suffix in new[] { "", ".2", ".3", ".4", ".5" })
            AppContext.SetSwitch("Switch.UseLegacyAccessibilityFeatures" + suffix, false);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try {
            using (var window = new PanelForm()) {
                window.Listen();
                Application.Run();
            }
        } catch { Environment.ExitCode = 1; }
    }

    PanelForm() {
        var init = json.Deserialize<Row>(input.ReadLine());
        words = json.Deserialize<Dictionary<string,Row>>(File.ReadAllText(Path.Combine("gui","strings.json"), Encoding.UTF8));
        closeToTray = Flag(init,"closeToTray");
        minimizeToTray = Flag(init,"minimizeToTray");
        lang = S(init,"language");
        if (lang == "system") lang = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? "zh" : "en";
        string theme = S(init,"theme");
        dark = !SystemInformation.HighContrast && (theme == "dark" || (theme == "system" &&
            Convert.ToInt32(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1)) == 0));
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96,96);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI",10);
        Icon = SystemIcons.Application;
        Name = "TcmManager";
        Text = "TryCuaManager";
        MinimumSize = new Size(880,620);
        ClientSize = new Size(1020,660);
        Padding = new Padding(10);
        sessionsPage();
        permissionsPage();
        settingsPage();
        language = B("language",delegate {
            lang = lang == "zh" ? "en" : "zh";
            Send(new {op="language",value=lang});
            Translate();
            feedback.Text = "";
        });
        var header = Flow(status, B("pause",Pause), B("resume",ResumeWork), B("emergency",Emergency),
                          language, B("toTray",Hide));
        header.Dock = DockStyle.Top;
        tabs.TabIndex=1;
        feedback.TabIndex=2;
        Controls.Add(tabs);
        Controls.Add(feedback);
        Controls.Add(header);
        var menu = new ContextMenuStrip { Name="trayMenu", AccessibleName="TryCuaManager" };
        MenuItem(menu,"show",delegate { Display(true,null); });
        MenuItem(menu,"permissions",delegate { Display(true,"permissions"); });
        MenuItem(menu,"timer",delegate { Display(true,"settings"); });
        menu.Items.Add(new ToolStripSeparator());
        MenuItem(menu,"pause",Pause);
        MenuItem(menu,"pin",Pin);
        MenuItem(menu,"emergency",Emergency);
        MenuItem(menu,"folder",delegate { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.CurrentDirectory){UseShellExecute=true}); });
        menu.Items.Add(new ToolStripSeparator());
        MenuItem(menu,"exitPanel",QuitPanel);
        MenuItem(menu,"quit",delegate { Ask(new {op="quit"},T("quitWarning")); });
        tray.ContextMenuStrip=menu;
        tray.Icon=Icon;
        tray.Text="TryCuaManager";
        tray.DoubleClick+=delegate { Display(true,null); };
        tray.BalloonTipClicked+=delegate { Display(true,"permissions"); };
        tray.Visible=true;
        Translate();
        if (dark) {
            PaintDark(this);
            PaintDark(menu);
            menu.RenderMode=ToolStripRenderMode.System;
            foreach(ToolStripItem item in menu.Items) { item.ForeColor=ForeColor; item.BackColor=BackColor; }
        }
        FormClosing+=delegate(object sender,FormClosingEventArgs e) {
            if (closing || e.CloseReason!=CloseReason.UserClosing) return;
            e.Cancel=true;
            if (closeToTray) Hide(); else QuitPanel();
        };
        Resize+=delegate { if (minimizeToTray && WindowState==FormWindowState.Minimized) Hide(); };
        VisibleChanged+=delegate { Visibility(""); QueueActionPaint(); };
        tabs.SelectedIndexChanged+=delegate { QueueActionPaint(); };
        elevationLimits.VisibleChanged+=delegate { QueueActionPaint(); };
        ResizeEnd+=delegate { QueueActionPaint(); };
        Activated+=delegate { Visibility(""); };
        Deactivate+=delegate { Visibility(""); };
    }

    // Auto-sized rows can move after Show or a page change. Redraw only the
    // visible actions after layout finishes, never the full form on each poll.
    void QueueActionPaint() {
        if (paintQueued || closing || !Visible || !IsHandleCreated) return;
        paintQueued=true;
        BeginInvoke((Action)delegate {
            paintQueued=false;
            if (closing || !Visible || IsDisposed) return;
            foreach (ButtonBase b in actions)
                if (b.Visible && b.IsHandleCreated) b.Invalidate();
        });
    }
    void Listen() {
        var handle = Handle;
        var reader = new Thread(delegate() {
            try {
                string line;
                while ((line=input.ReadLine())!=null) {
                    string message=line;
                    BeginInvoke((Action)delegate { Receive(json.Deserialize<Row>(message)); });
                }
            } catch { }
            try { BeginInvoke((Action)Shutdown); } catch { }
        });
        reader.IsBackground=true;
        reader.Start();
        Send(new {op="ready"});
        Send(new {op="language",value=lang});
    }
    void Send(object value) {
        if (closing) return;
        try { output.WriteLine(json.Serialize(value)); } catch { Shutdown(); }
    }
    void Shutdown() {
        if (closing) return;
        closing=true;
        tray.Visible=false;
        tray.Dispose();
        Close();
        Application.ExitThread();
    }
    void QuitPanel() { Send(new {op="exit"}); }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr handle);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();
    void Visibility(string id) {
        if (closing || !IsHandleCreated) return;
        Send(new {op="visibility",id=id,visible=IsWindowVisible(Handle),focused=GetForegroundWindow()==Handle});
    }
    void Display(bool show,string page) {
        if (!show) { Hide();return; }
        if (page!=null && tabs.TabPages.ContainsKey(page)) tabs.SelectedTab=tabs.TabPages[page];
        if (WindowState==FormWindowState.Minimized) WindowState=FormWindowState.Normal;
        Show();
        Activate();
    }
    void Ask(object command,string detail) {
        if (question!=null) return;
        question=detail;
        Send(new {op="ask",command=command});
    }
    void Receive(Row v) {
        switch(S(v,"type")) {
            case "display":
                requested=S(v,"requestId");
                Display(Flag(v,"visible"),S(v,"page"));
                RefreshState();
                Visibility(S(v,"id"));
                break;
            case "state":
                state=v;
                RefreshState();
                break;
            case "notify":
                requested=S(v,"requestId");
                tray.ShowBalloonTip(5000,"TryCuaManager",T("newRequest"),ToolTipIcon.Info);
                break;
            case "confirm":
                bool yes=question!=null && Confirm(question);
                question=null;
                Send(new {op="answer",yes=yes,nonce=S(v,"nonce")});
                break;
            case "error":
                question=null;
                feedback.Text=T("error")+"   "+S(v,"error");
                if(!Visible)tray.ShowBalloonTip(4000,"TryCuaManager",feedback.Text,ToolTipIcon.Warning);
                break;
            case "success": feedback.Text=T("done");break;
        }
    }
    bool Confirm(string detail) {
        using(var d=new Form {Text=T("confirm"),Name="review",Font=Font,ShowInTaskbar=false,Icon=Icon,
            StartPosition=FormStartPosition.CenterParent,MaximizeBox=false,MinimizeBox=false,ClientSize=new Size(540,280)}) {
            var yes = new PanelButton {Name="accept",Text=T("accept"),AutoSize=true,DialogResult=DialogResult.Yes};
            var no = new PanelButton {Name="cancel",Text=T("cancel"),AutoSize=true,DialogResult=DialogResult.Cancel};
            var buttons=Flow(no,yes);
            buttons.Dock=DockStyle.Bottom;
            var body=new TextBox {Name="scope",ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Dock=DockStyle.Fill,
                Text=detail,AccessibleName=T("scope"),TabStop=false};
            d.Controls.Add(body);d.Controls.Add(buttons);
            d.AcceptButton=no;d.CancelButton=no;
            if(dark)PaintDark(d);
            d.Shown+=delegate { no.Focus(); };
            return d.ShowDialog(this)==DialogResult.Yes;
        }
    }
    void Translate() {
        foreach(var change in labels)change();
        language.Text=lang=="zh"?"English":"中文";
        language.AccessibleName=language.Text;
        RefreshState();
        QueueActionPaint();
    }
    void RefreshState() {
        if(state.Count==0)return;
        string summary="TCM    "+T(S(state,"mode"))+"     "+T("active")+" "+S(state,"active")+"     "+T("queued")+" "+S(state,"queued");
        if (status.Text!=summary) {status.Text=summary; QueueActionPaint();}
        UpdateSessions();
        UpdateRequests();
        UpdateSettings();
    }
}
