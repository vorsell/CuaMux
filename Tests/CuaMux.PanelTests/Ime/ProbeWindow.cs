using CuaMux.Panel;

namespace CuaMux.PanelTests.Ime;

internal sealed partial class ProbeWindow : Form
{
    private readonly Design d;
    private readonly InputTrace log;
    private readonly TextBox sample;
    private readonly Label status,footer;
    private readonly ListView history;
    private readonly System.Windows.Forms.Timer tick=new(){Interval=65};
    private readonly TableLayoutPanel cases,second;
    private readonly Dictionary<string,Button> buttons=[];
    private readonly Dictionary<string,int> clicks=[];
    private int result=1,revision;
    private Button? confirm,cancel;
    private DialogResult reply;

    internal static int Run(bool automatic)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var log=new InputTrace(automatic);
        using var window=new ProbeWindow(log,automatic);
        Console.WriteLine(log.Folder);
        Application.Run(window);
        return automatic?window.result:0;
    }

    private ProbeWindow(InputTrace trace,bool auto)
    {
        log=trace;
        Text="输入法诊断  ·  CuaMux  "+(auto?"自动对照":"手动对照");
        Name="ImeProbe";
        AutoScaleMode=AutoScaleMode.None;
        StartPosition=FormStartPosition.CenterScreen;
        d=new Design(DeviceDpi,"light");
        ClientSize=new(d.U(760),d.U(466));
        MinimumSize=SizeFromClientSize(new(d.U(722),d.U(418)));
        Padding=d.Pad(16);
        d.Style(this);
        log.Watch(this,"主窗口");
        var root=d.Stack(34,30,40,46,46,44,-100,30);
        Controls.Add(root);
        log.Watch(root,"内容区");
        status=d.Label("Status","",d.Strong,d.Accent);
        root.Controls.Add(status);
        root.Controls.Add(d.Label("Guide","先在输入框切到清风中文，再长按一个按钮，观察按下和松开时的中英文指示。",d.Normal,d.Hint));
        sample=new TextBox{Name="Sample",AccessibleName="输入法测试框",Dock=DockStyle.Fill,
            Font=d.ActionFont,Margin=new(0,d.U(4),0,0),PlaceholderText="点这里获得输入焦点，无需打字"};
        root.Controls.Add(sample);
        log.Watch(sample,"输入框");

        cases=d.Row(-1,-1,-1,-1);
        root.Controls.Add(cases);
        second=d.Row(-1,-1,-1,-1);
        root.Controls.Add(second);
        log.Watch(cases,"第一行");
        log.Watch(second,"第二行");
        Rebuild();
        Add(second,0,"E","E   确认弹窗",d.Button("E","",null),ShowTestDialog);
        var explicitMode=new Button();
        ((Control)explicitMode).ImeMode=ImeMode.NoControl;
        Add(second,1,"F","F   属性 NoControl",explicitMode);
        Add(second,2,"G","G   默认 NoControl",new NeutralButton());
        log.Mark("初始化完成");
        footer=d.Label("Hint","D 和 H 都会重建按钮。记录不含输入内容。「无上下文」不代表已切到英文。",d.Small,d.Hint);
        history=new ListView{Name="Events",AccessibleName="焦点和输入法事件",Dock=DockStyle.Fill,View=View.Details,
            BorderStyle=BorderStyle.None,BackColor=d.Card,ForeColor=d.Ink,Font=d.Small,FullRowSelect=true,
            HeaderStyle=ColumnHeaderStyle.Nonclickable,Margin=Padding.Empty,MultiSelect=false};
        var bar=d.Row(-1,116,104,104,104);
        log.Watch(bar,"工具栏");
        bar.Controls.Add(d.Label("Title","事件记录",d.Section));
        var back=d.Button("Return","回到输入框",()=>sample.Focus(),accent:true);
        var mark=d.Button("Mark","分隔记录",()=>log.Mark("──── 分隔 ────"));
        var export=d.Button("Export","导出记录",()=>
        {
            log.Mark("导出");log.Drain();
            string name=$"Export-{DateTime.Now:HHmmss-fff}.jsonl";
            File.Copy(Path.Combine(log.Folder,"Events.jsonl"),Path.Combine(log.Folder,name));
            footer.Text=$"已保存至 Results / DesktopTests / Ime / {Path.GetFileName(log.Folder)} / {name}";
        });
        var clear=d.Button("Clear","清空显示",()=>{log.Drain();history.Items.Clear();log.Mark("清空显示");});
        Fit(back,0);Fit(mark,1);Fit(clear,2);Fit(export,3);
        bar.Controls.Add(back);bar.Controls.Add(mark);bar.Controls.Add(clear);bar.Controls.Add(export);
        log.Watch(back,"返回");log.Watch(export,"导出");
        root.Controls.Add(bar);
        log.Watch(mark,"分隔");log.Watch(clear,"清空");
        foreach(var (name,width) in new[]{("秒",72),("事件",142),("来源",82),("当前焦点",94),("布局",96),("焦点 IME / 模式",180)})
            history.Columns.Add(name,d.U(width));
        root.Controls.Add(history);
        log.Watch(history,"记录表");
        root.Controls.Add(footer);
        Activated+=(_,_)=>log.Mark("窗口激活");
        Deactivate+=(_,_)=>log.Mark("窗口失焦");
        tick.Tick+=(_,_)=>RefreshTrace();
        Shown+=(_,_)=>{
            sample.Focus();
            log.Mark(auto?"自动开始":"手动开始");
            RefreshTrace();tick.Start();
            if(auto) BeginInvoke(RunCases);
        };
        FormClosed+=(_,_)=>{tick.Stop();log.Mark("关闭");log.Drain();};
        ActiveControl=sample;
    }

    private void Fit(Button button,int column)
    {
        button.Dock=DockStyle.Fill;
        button.Margin=new(0,d.U(4),d.U(column==3?0:8),d.U(4));
    }

    private void Add(TableLayoutPanel row,int column,string id,string title,Button button,Action? action=null)
    {
        button.TabIndex=column;
        button.Name=id;button.Text=title;button.AccessibleName=title;
        button.Font=d.ButtonFont;
        if(button is not PanelButton) button.UseVisualStyleBackColor=true;
        Fit(button,column);
        buttons[id]=button;
        log.Watch(button,id);
        button.Click+=(_,_)=>
        {
            if(InvokeRequired) BeginInvoke(Clicked);
            else Clicked();
        };
        void Clicked()
        {
            clicks[id]=clicks.GetValueOrDefault(id)+1;
            footer.Text=$"{title}    ·    第 {clicks[id]} 次    ·    已记录到 Events.jsonl";
            action?.Invoke();
        }
        row.Controls.Add(button,column,0);
    }

    private void Rebuild(bool single=false)
    {
        cases.SuspendLayout();
        second.SuspendLayout();
        try
        {
            if(single) buttons["C"].Dispose();
            else
            {
                foreach(var previous in cases.Controls.Cast<Control>().ToArray()) previous.Dispose();
                Add(cases,0,"A","A   普通按钮",new Button());
                Add(cases,1,"B","B   面板按钮",d.Button("B","",null));
                Add(cases,3,"D","D   重建整行",d.Button("D","",null),()=>Defer("D"));
                if(buttons.TryGetValue("H",out var alternative)) alternative.Dispose();
                Add(second,3,"H","H   对照重建",new NeutralButton(),()=>Defer("H"));
            }
            Add(cases,2,"C","C   重建自身",d.Button("C","",null),()=>Defer("C"));
        }
        finally {cases.ResumeLayout(true);second.ResumeLayout(true);}
    }

    private void Defer(string target)=>BeginInvoke(()=>
    {
        if(IsDisposed) return;
        bool single=target=="C";
        log.Mark("重建前",target);
        Rebuild(single);
        log.Mark("重建后",target);
        footer.Text=$"已重建{(single?"按钮":"第一行及 H")}    ·    第 {++revision} 次    ·    没有修改任何设置";
    });

    private void ShowTestDialog()
    {
        using var dialog=new Form{Text="确认操作  ·  输入法测试",Name="ImeModal",
            StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,
            MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false,AutoScaleMode=AutoScaleMode.None,
            Padding=d.Pad(16),ClientSize=new(d.U(390),d.U(150))};
        d.Style(dialog);
        log.Watch(dialog,"弹窗");
        var body=d.Stack(36,-100,46);
        dialog.Controls.Add(body);
        log.Watch(body,"弹窗内容");
        body.Controls.Add(d.Label("Prompt","模拟确认",d.Section));
        body.Controls.Add(d.Label("Details","确认和取消只记录焦点变化，不会修改权限。",d.Normal,d.Hint));
        var row=d.Row(-1,103,96);
        body.Controls.Add(row);
        log.Watch(row,"弹窗按钮");
        cancel=d.Button("Cancel","取消",null,accent:true);
        confirm=d.Button("Confirm","确认",null);
        Fit(cancel,1);Fit(confirm,3);
        row.Controls.Add(cancel,1,0);row.Controls.Add(confirm,2,0);
        cancel.DialogResult=DialogResult.Cancel;
        confirm.DialogResult=DialogResult.OK;
        log.Watch(cancel,"取消");log.Watch(confirm,"确认");
        dialog.AcceptButton=cancel;dialog.CancelButton=cancel;dialog.ActiveControl=cancel;
        dialog.Shown+=(_,_)=>log.Mark("弹窗显示","E");
        log.Mark("打开弹窗","E");
        reply=dialog.ShowDialog(this);
        log.Mark(reply==DialogResult.OK?"已确认":"已取消","E");
        confirm=cancel=null;
    }

    private void RefreshTrace()
    {
        log.Mark();
        log.Drain(entry=>
        {
            var s=entry.Current;
            var item=new ListViewItem(new[]{(entry.Ms/1000d).ToString("F3"),entry.Event,entry.Target,s.Focus,s.Layout,s.Ime.ToString()});
            if(entry.Event is "按下" or "松开" or "Click" or "重建后") item.ForeColor=d.Accent;
            history.Items.Add(item);
            if(history.Items.Count>250) history.Items.RemoveAt(0);
            item.EnsureVisible();
        });
        var current=log.Current;
        status.Text=$"焦点  {current.Focus}        键盘布局  {current.Layout}        IME  {current.Ime}";
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing) tick.Dispose();
        base.Dispose(disposing);
        if(disposing) d.Dispose();
    }

    private sealed class NeutralButton : Button
    {
        protected override ImeMode DefaultImeMode=>ImeMode.NoControl;
    }
}
