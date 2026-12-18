using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Row = System.Collections.Generic.Dictionary<string,object>;

sealed partial class PanelForm {

    ListView sessions;
    TextBox sessionInfo, note;
    string editingSession;
    void sessionsPage() {
        sessions=Grid("sessionList",new[]{"context","app","pid","owner","expires","action","status"},new[]{135,155,70,174,148,100,112});
        sessionInfo=Details("details",102);
        sessions.SelectedIndexChanged+=delegate { ShowSession(); };
        note=new TextBox {Name="note",Width=330,MaxLength=80,Margin=new Padding(4,7,4,4)};
        labels.Add(delegate { note.AccessibleName=T("note"); });
        var save=B("saveNote",delegate {
            if(String.IsNullOrEmpty(editingSession)){feedback.Text=T("selectSession");return;}
            Send(new {op="note",id=editingSession,text=note.Text});
        });
        Page("sessions",sessions,sessionInfo,Flow(L("note"),note,save),Flow(
            B("renew",delegate { SessionAction("renew"); }),
            B("pauseSession",delegate { SessionAction("pause"); }),
            B("resumeSession",delegate { SessionAction("resume"); }),
            B("release",delegate { SessionAction("release"); })));
    }
    void SessionAction(string op) {
        var row=Selected(sessions);
        if(row==null){feedback.Text=T("selectSession");return;}
        Ask(new {op="session",id=S(row,"session"),command=op}, T(op)+"   "+S(row,"context")+"\r\n"+S(row,"session"));
    }
    void ShowSession() {
        var row=Selected(sessions);
        if(editingSession!=S(row,"session")) {
            editingSession=S(row,"session");note.Text=S(row,"note");
        }
        sessionInfo.Text=row==null?T("empty"):
            S(row,"session")+"    "+T("holder")+"  "+S(row,"holder")+"\r\n"+
            T("privilege")+"    "+S(row,"executor")+" → "+S(row,"target")+"   "+S(row,"relation")+"\r\n"+
            "AXTree    "+(S(row,"probe")=="" || S(row,"probe")=="unknown" ? T("notProbed") : S(row,"probe")+"   "+S(row,"coverage")+"   "+T("nodes")+" "+S(row,"nodes")+"    "+T("source")+" "+S(row,"source"));
    }
    void UpdateSessions() {
        Populate(sessions,"sessions","session",delegate(Row r) {return new[]{S(r,"context"),S(r,"app"),S(r,"pid"),S(r,"owner"),When(r,"expires"),S(r,"action"),Flag(r,"paused")?T("paused"):T("running")};});
        ShowSession();
    }
}
