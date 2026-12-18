using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Row = System.Collections.Generic.Dictionary<string,object>;

sealed partial class PanelForm {

    TextBox machine;
    ComboBox scheduleType;
    CheckBox elevated,includeInput;
    NumericUpDown delay;
    DateTimePicker at;
    void settingsPage() {
        machine=Details("details",210);
        machine.Dock=DockStyle.Fill;
        includeInput=Check("includeInput");
        elevated=Check("highOnly");
        scheduleType=Choice("timer","after","idle","emptyTimer","at");
        delay=Number("seconds",2592000,3600);
        delay.Minimum=1;
        at=new DateTimePicker {Name="time",CustomFormat="HH:mm",Format=DateTimePickerFormat.Custom,ShowUpDown=true,Width=90,Margin=new Padding(5,7,4,4)};
        labels.Add(delegate { at.AccessibleName=T("at"); });
        scheduleType.SelectedIndexChanged+=delegate { at.Enabled=scheduleType.SelectedIndex==3; delay.Enabled=!at.Enabled; };
        Page("settings",machine,
            Flow(B("wake",delegate { Ask(new{op="wake"},T("wake")); }), B("standby",delegate { Send(new {op="standby"}); }),B("pin",Pin),includeInput),
            Flow(L("timer"),scheduleType,L("seconds"),delay,at,elevated),
            Flow(B("schedule",delegate { Schedule(false); }), B("cancelTimer",delegate { Schedule(true); }),B("quit",delegate { Ask(new {op="quit"},T("quitWarning")); })));
    }
    void Pause() {Send(new {op="pause"});}
    void Emergency() {Send(new {op="emergency"});}
    void ResumeWork() {
        Ask(new {op="resume",includeInput=includeInput.Checked},T("resume")+"\r\n"+T(includeInput.Checked?"resumeWarning":"resumeSafe"));
    }
    void Pin() { Ask(new {op="pin",value=!Flag(state,"pinned")},T(Flag(state,"pinned")?"unpin":"keep")); }
    void Schedule(bool cancel) {
        bool high=elevated.Checked;
        var cmd=new Row{{"op","schedule"},{"elevated",high}};
        string detail=T(high?"highOnly":"whole");
        if(cancel){cmd["cancel"]=true;detail+="    "+T("cancelTimer");}
        else if(scheduleType.SelectedIndex==3) {cmd["at"]=at.Text;detail+="    "+at.Text;}
        else {
            cmd[scheduleType.SelectedIndex==0?"afterSeconds":"idleSeconds"]=(int)delay.Value;
            cmd["whenNoSessions"]=scheduleType.SelectedIndex==2;
            detail+="    "+scheduleType.Text+"    "+delay.Value+" s";
        }
        Ask(cmd,detail);
    }
    string HotkeyStatus(Row h) {
        if(!Flag(h,"enabled"))return T("disabled");
        string key=S(h,"hotkey")+"    ";
        if(Flag(h,"switching"))return key+T("hotkeySwitching");
        if(!Flag(h,"hookReady"))return key+T("stopped")+"    "+S(h,"error");
        if(S(h,"source")=="elevated")key+=T("hotkeyElevated")+"    ";
        if(!String.IsNullOrEmpty(S(h,"fallback")))key+=T("hotkeyFallback")+"    ";
        string coverage=S(h,"coverage");
        string message=coverage=="insufficient"?T("hotkeyHigher"):
            coverage=="compatible"?T("hotkeyMatched"):T("hotkeyUnknown");
        string level=S(h,"listenerLevel");
        if(coverage=="compatible" && (level=="medium" || level=="low" || level=="untrusted"))
            message+="    "+T("hotkeyLimit");
        return key+message;
    }
    void UpdateSettings() {
        var h=Get(state,"hotkey") as Row;
        var lines=new List<string>{
            T("started")+"    "+When(state,"started")+"      "+T(Flag(state,"pinned")?"keep":"unpin"),
            "TC    "+T(S(state,"backend"))+"    "+S(state,"port")+"    "+S(state,"version")+"    "+S(state,"compatibility"),
            T("high")+"    "+T(S(state,"high"))+"    "+S(state,"highPort")+"    "+S(state,"highMode")+"    "+T("grants")+" "+S(state,"grants"),
            T("hotkey")+"    "+HotkeyStatus(h),
            T("held")+"    "+S(state,"held"),"",T("plans")
        };
        foreach(var p in Rows("plans"))lines.Add(T(S(p,"target")=="manager"?"whole":"highOnly")+"    "+T(S(p,"kind")=="empty"?"emptyTimer":S(p,"kind"))+"    "+When(p,"deadline")+"    "+S(p,"remainingSeconds")+" s");
        string value=String.Join("\r\n\r\n",lines);
        if(machine.Text!=value)machine.Text=value;
    }
}
