using CuaMux.Contracts;
using Control=System.Windows.Forms.Control;

namespace CuaMux.Panel;

internal sealed partial class MainWindow
{
    private Form Dialog(string id,int height,int width=620)
    {
        var form=new Form{Name=id+"Dialog",Text=T(id),AccessibleName=T(id),StartPosition=FormStartPosition.CenterParent,
            FormBorderStyle=FormBorderStyle.FixedDialog,ShowInTaskbar=false,MaximizeBox=false,MinimizeBox=false,
            AutoScaleMode=AutoScaleMode.None,Padding=d.Pad(18),ClientSize=new(d.U(width),d.U(height))};
        d.Style(form);
        return form;
    }
    // Snapshot the action before opening the modal loop. No implicit approval on Enter.
    private bool Confirm(string action)
    {
        bool restart=action=="restartManager";
        bool preferCancel=restart || action is "recover" or "quit";
        using var dialog=Dialog(action,restart?184:158,restart?504:464);
        var body=d.Stack(-100,46);
        var message=d.Label("Question",T(action+"Ask"));
        message.AutoEllipsis=false;
        body.Controls.Add(message);
        var cancel=d.Button("Cancel",T("cancel"),()=>dialog.DialogResult=DialogResult.Cancel,100);
        var confirm=d.Button("Confirm",T(action).TrimEnd('…'),()=>dialog.DialogResult=DialogResult.OK,
            accent:!preferCancel);
        if(preferCancel)
        {
            cancel.BackColor=d.Solid;
            cancel.ForeColor=d.SolidInk;
            cancel.Font=d.Strong;
            cancel.FlatAppearance.BorderSize=0;
            confirm.FlatAppearance.BorderColor=d.Outline;
        }
        var bar=d.Bar(confirm,cancel);
        bar.FlowDirection=FlowDirection.RightToLeft;
        bar.AutoScroll=false;
        confirm.Margin=new(d.U(10),d.U(6),0,0);
        cancel.Margin=new(0,d.U(6),0,0);
        cancel.TabIndex=0;
        confirm.TabIndex=1;
        body.Controls.Add(bar);
        dialog.Controls.Add(body);
        cancel.DialogResult=DialogResult.Cancel;
        dialog.CancelButton=cancel;
        dialog.AcceptButton=cancel;
        dialog.ActiveControl=cancel;
        bool accepted=dialog.ShowDialog(this)==DialogResult.OK && !ending;
        Presence();
        return accepted;
    }

    private Control Actions(Form dialog,out Button ok)
    {
        ok=d.Button("Confirm",T("confirm"),()=>dialog.DialogResult=DialogResult.OK,110,true);
        var cancel=d.Button("Cancel",T("cancel"),()=>dialog.DialogResult=DialogResult.Cancel,110);
        cancel.DialogResult=DialogResult.Cancel;
        dialog.CancelButton=cancel;
        return d.Bar(cancel,ok);
    }
    private CheckBox Choice(string key,bool value=false)=>new(){Name=key,Text=T(key),AccessibleName=T(key),
        AutoSize=true,Checked=value,ForeColor=d.Ink,Margin=new(0,d.U(5),d.U(12),d.U(4))};
    private void Review()
    {
        if(Ticket is not {} t) return;
        using var dialog=Dialog("approve",419);
        var body=d.Stack(35,31,32,42,36,42,50,-100,45);
        dialog.Controls.Add(body);
        body.Controls.Add(d.Label("ApprovalTitle",t.Owner+"   ·   "+T(t.Kind),d.Strong));
        body.Controls.Add(d.Label("ActorId",T("clientId")+"   "+t.Actor));
        body.Controls.Add(d.Label("Scope",T("scope")+"   "+(t.Target=="*"?T("global"):t.Target)));
        body.Controls.Add(d.Label("ScopeHint",T("approvalTip"),d.Small,d.Hint));
        var labels=d.Bar();
        var seconds=d.Number("duration",t.Duration,t.Duration);
        var count=d.Number("operations",Math.Max(1,t.Operations),Math.Max(1,t.Operations));
        Label Caption(string key)
        {
            var l=d.Label(key+"Label",T(key));
            l.Dock=DockStyle.None;l.Width=d.U(164);l.Height=d.U(30);return l;
        }
        labels.Controls.Add(Caption("duration"));
        if(t.Operations>0) labels.Controls.Add(Caption("operations"));
        body.Controls.Add(labels);
        seconds.Margin=new(0,0,d.U(52),0);
        count.Margin=Padding.Empty;
        var numbers=d.Bar(seconds);
        if(t.Operations>0) numbers.Controls.Add(count);
        body.Controls.Add(numbers);
        var choices=t.Abilities.Select(a=>Choice(a.ToString(),true)).ToArray();
        body.Controls.Add(d.Bar(choices));
        body.Controls.Add(d.Label("IdentityHint",T("trustTip"),d.Small,d.Hint));
        body.Controls.Add(Actions(dialog,out var ok));
        foreach(var c in choices)c.CheckedChanged+=(_,_)=>ok.Enabled=choices.Any(x=>x.Checked);
        if(dialog.ShowDialog(this)==DialogResult.OK && !ending)
            Send(new(PanelAction.Approve,t.Id,t.Version,Seconds:(int)seconds.Value,
                Operations:t.Operations>0?(int)count.Value:null,Abilities:t.Abilities.Length==0?null:
                t.Abilities.Where((_,i)=>choices[i].Checked).ToArray()));
        Presence();
    }

    private void Grant()
    {
        if(Actor is not {} actor)return;
        using var dialog=Dialog("grant",478);
        var body=d.Stack(34,28,34,34,46,36,34,40,43,-100,45);
        dialog.Controls.Add(body);
        body.Controls.Add(d.Label("ActorName",actor.Name,d.Strong));
        body.Controls.Add(d.Label("ActorId",T("clientId")+"   "+actor.Id));
        body.Controls.Add(d.Label("TrustHint",T("trustTip"),d.Small,d.Hint));
        body.Controls.Add(d.Label("ScopeLabel",T("scope"),d.Strong));
        var rows=latest!.View.Sessions;
        var scopes=new[]{T("global")}.Concat(rows.Select(s=>s.Owner+" / "+s.Context+" · "+s.Id[..8])).ToArray();
        Action refresh=()=>{};
        var scope=d.Combo("scope",548,scopes,0,_=>refresh());
        body.Controls.Add(d.Bar(scope));
        var choices=new[]{"Read","Sessions","Runtime","Review","Stop","Resume","Gui"}.Select(k=>Choice(k)).ToArray();
        body.Controls.Add(d.Bar(choices[..4]));
        body.Controls.Add(d.Bar(choices[4..]));
        var duration=d.Number("duration",1800);
        var forever=Choice("forever");
        forever.CheckedChanged+=(_,_)=>duration.Enabled=!forever.Checked;
        var label=d.Label("DurationLabel",T("duration"));
        label.Dock=DockStyle.None;label.Size=new(d.U(165),d.U(38));
        body.Controls.Add(d.Bar(label,duration,forever));
        var conflict=d.Label("Conflict","",d.Small,d.Hint);
        body.Controls.Add(conflict);
        body.Controls.Add(d.Label("RightsHint",T("grantTip"),d.Small,d.Hint));
        body.Controls.Add(Actions(dialog,out var ok));
        string? Scope()=>scope.CommittedIndex==0?null:rows[scope.CommittedIndex-1].Id;
        refresh=()=>
        {
            var selected=Scope();
            var list=latest.View.Actors;
            var unavailable=new List<string>();
            foreach(var c in choices)
            {
                bool busy=c.Name switch
                {
                    "Runtime"=>selected!=null || list.Any(a=>a.Rights.Contains("Runtime")),
                    "Sessions"=>R.Exclusive && list.Any(a=>a.Rights.Contains("Sessions") &&
                        (a.Session==null || selected==null || a.Session==selected)),
                    "Stop" or "Resume"=>selected!=null,
                    _=>false
                };
                c.Enabled=!busy;
                if(busy) unavailable.Add(T(c.Name));
            }
            conflict.Text=unavailable.Count==0?T(R.Exclusive?"exclusive":"shared"):
                T("inUse")+"   "+string.Join(" / ",unavailable);
            ok.Enabled=choices.Any(c=>c.Enabled && c.Checked);
        };
        foreach(var c in choices)c.CheckedChanged+=(_,_)=>refresh();
        refresh();
        if(dialog.ShowDialog(this)==DialogResult.OK && !ending)
            Send(new(PanelAction.Grant,actor.Id,actor.Version,Scope(),forever.Checked?null:(int)duration.Value,
                Rights:choices.Where(c=>c.Enabled && c.Checked).Select(c=>c.Name).ToArray()));
        Presence();
    }
}
