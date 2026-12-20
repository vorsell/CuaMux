using CuaMux.Contracts;
using Control=System.Windows.Forms.Control;
using static CuaMux.Panel.Labels;

namespace CuaMux.Panel;

internal sealed partial class MainWindow
{
    private SectionIcon statusIcon=null!;
    private PanelCombo scheduleMode=null!;

    private Control RuntimePage()
    {
        metrics.Clear();
        var panel=new System.Windows.Forms.Panel{Dock=DockStyle.Fill,AutoScroll=true,Margin=Padding.Empty};
        // Share spare height between cards and gutters. On very small work areas
        // keep the controls usable and let the outer panel scroll.
        var layout=d.Stack(-110,-15,-205,-15,-167,-15,-84);
        panel.AutoScrollMinSize=new Size(0,d.U(540));
        layout.MaximumSize=new Size(0,d.U(700));
        panel.Controls.Add(layout);

        var summary=d.Row(-31,16,-38,16,-31);
        summary.Controls.Add(Metric("status",Symbol.Pulse,Tone.Positive),0,0);
        summary.Controls.Add(Metric("queue",Symbol.Queue,Tone.Action),2,0);
        summary.Controls.Add(Metric("idleTime",Symbol.Timer,Tone.Neutral),4,0);
        layout.Controls.Add(summary,0,0);

        var details=d.Row(-50,16,-50);
        var services=d.Stack(58,-33,-33,-34,38);
        services.Controls.Add(Toolbar(d.Label("Services",T("executorGroup"),d.Section),
            B("wake",()=>Send(new(PanelAction.Wake)),accent:true),
            B("standby",()=>Send(new(PanelAction.Standby)))));
        foreach(string key in new[]{"worker","broker","highWorker"}) services.Controls.Add(Reading(key));
        services.Controls.Add(d.Label("StandbyHint",T("standbyHint"),d.Small,d.Hint));
        details.Controls.Add(Sheet(services),0,0);

        var safety=d.Stack(58,-33,-33,-34,38);
        safety.Controls.Add(d.Label("Safety",T("protectionGroup"),d.Section));
        foreach(string key in new[]{"environment","listener","coverage"}) safety.Controls.Add(Reading(key));
        safety.Controls.Add(health=d.Label("Health","",d.Small,d.Hint));
        details.Controls.Add(Sheet(safety),2,0);
        layout.Controls.Add(details,0,2);
        layout.Controls.Add(ScheduleCard(),0,4);

        var panelRow=d.Stack(-100);
        var panelTitle=d.Stack(-50,-50);
        var heading=d.Label("panelGroup",T("panelGroup"),d.Section);
        heading.TextAlign=ContentAlignment.BottomLeft;
        var note=d.Label("panelGroupHint",T("note"),d.Small,d.Hint);
        note.TextAlign=ContentAlignment.TopLeft;
        panelTitle.Controls.Add(heading);
        panelTitle.Controls.Add(note);
        var commands=d.Row(-100,0);
        commands.Controls.Add(panelTitle,0,0);
        commands.Controls.Add(ActionBar(B("restartPanel",()=>Send(new(PanelAction.RestartPanel))),
            B("exit",()=>Send(new(PanelAction.Exit)))),1,0);
        panelRow.Controls.Add(commands);
        layout.Controls.Add(Sheet(panelRow),0,6);
        return panel;
    }

    private void RestartManager()
    {
        int epoch=R.Epoch;
        if(Confirm("restartManager")) Send(new(PanelAction.RestartManager,Epoch:epoch));
    }

    private Control Metric(string key,Symbol icon,Tone tone)
    {
        var card=d.Stack(12,40,-100,12);
        var top=d.Row(34,10,-100);
        var mark=new SectionIcon(d,icon,tone)
        {
            Size=new(d.U(34),d.U(34)),Anchor=AnchorStyles.Left,Margin=Padding.Empty,TabStop=false
        };
        if(key=="status") statusIcon=mark;
        top.Controls.Add(mark,0,0);
        top.Controls.Add(d.Label(key+"Label",T(key=="status"?"managerStatus":key),d.ButtonFont,d.Hint),2,0);
        card.Controls.Add(top,0,1);
        var value=metrics[key]=new MetricLabel(d)
        {
            Name=key+"Value",Font=d.Metric,Dock=DockStyle.Fill,Margin=Padding.Empty,
            UseMnemonic=false,ForeColor=d.Ink,TextAlign=ContentAlignment.MiddleLeft
        };
        card.Controls.Add(value,0,2);
        return Sheet(card);
    }

    private Control Reading(string key)
    {
        var row=d.Row(-50,-50);
        row.Controls.Add(d.Label(key+"Label",T(key),d.Normal,d.Hint));
        var value=metrics[key]=d.Label(key+"Value","",d.Strong);
        value.TextAlign=ContentAlignment.MiddleRight;
        row.Controls.Add(value);
        return row;
    }

    private Control ScheduleCard()
    {
        var card=d.Stack(-45,48,-40);
        var title=d.Row(104,-100,14,0);
        title.Controls.Add(d.Label("ScheduleTitle",T("managerGroup"),d.Section),0,0);
        schedule=d.Label("ScheduleState","",d.Normal,d.Accent);
        schedule.TextAlign=ContentAlignment.MiddleRight;
        title.Controls.Add(schedule,1,0);
        title.Controls.Add(ActionBar(B("clearPlan",()=>Send(new(PanelAction.CancelPlan)))),3,0);
        card.Controls.Add(title,0,0);

        seconds=new TextBox{Name="seconds",AccessibleName=T("seconds"),Text="0",BorderStyle=BorderStyle.None,
            Font=d.ButtonFont,BackColor=d.Card,ForeColor=d.Ink,Dock=DockStyle.Top,TextAlign=HorizontalAlignment.Center};
        var field=TextField(seconds,92);
        var units=d.Label("ScheduleUnits",T("seconds"),d.Normal,d.Hint);
        units.Dock=DockStyle.None;
        units.Size=new(d.U(Language=="zh"?32:70),d.U(42));
        scheduleMode=d.Combo("scheduleMode",Language=="zh"?126:148,[T("after"),T("idle")],0,_=>ValidatePlan());
        var row=d.Row(-100,0);
        row.Controls.Add(d.Bar(field,units,scheduleMode),0,0);
        row.Controls.Add(ActionBar(B("quit",ScheduleOrQuit,accent:true,width:Language=="zh"?114:176),
            B("restartManager",RestartManager)),1,0);
        card.Controls.Add(row,0,1);
        card.Controls.Add(scheduleHint=d.Label("ScheduleHint",T("shutdownHelp"),d.Small,d.Hint),0,2);
        seconds.TextChanged+=(_,_)=>ValidatePlan();
        return Sheet(card);
    }
}

// Pick a fitting face at paint time. Changing Label.Font during layout can
// restore its original size and clip an otherwise full-width docked label.
internal sealed class MetricLabel(Design design) : Label
{
    private readonly Font[] sizes=[design.Metric,design.Brand,design.Section,design.Strong];
    protected override void OnPaint(PaintEventArgs e)
    {
        const TextFormatFlags flags=TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        foreach(var font in sizes)
        {
            if(font!=sizes[^1] && TextRenderer.MeasureText(e.Graphics,Text,font,Size.Empty,
                TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix).Width>ClientSize.Width) continue;
            TextRenderer.DrawText(e.Graphics,Text,font,ClientRectangle,ForeColor,flags);
            break;
        }
    }
}
