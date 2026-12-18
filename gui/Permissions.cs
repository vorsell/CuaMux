using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Row = System.Collections.Generic.Dictionary<string,object>;

sealed partial class PanelForm {

    ListView requests;
    TextBox scope;
    ComboBox roles;
    CheckBox inputAllowed,windowAllowed,limitScope;
    NumericUpDown seconds,count;
    Label controller;
    FlowLayoutPanel elevationLimits;
    readonly string[] levels={"read","sessions","runtime"};
    void permissionsPage() {
        requests=Grid("requests",new[]{"type","status","context","owner","app","expires","abilities"},new[]{115,100,132,145,135,150,155});
        controller=new Label {AutoSize=true,Margin=new Padding(6,6,4,4)};
        scope=Details("scope",85);
        roles=Choice("role","read","sessionRole","runtime");
        limitScope=Check("limitScope");
        inputAllowed=Check("input");
        windowAllowed=Check("window");
        seconds=Number("seconds",86400,0);
        count=Number("operations",100000,0);
        requests.SelectedIndexChanged+=delegate {
            seconds.Value=count.Value=0;
            inputAllowed.Checked=windowAllowed.Checked=false;
            ShowRequest();
        };
        elevationLimits=Flow(inputAllowed,windowAllowed,L("seconds"),seconds,L("operations"),count,L("unchanged"));
        Page("permissions",requests,scope,controller,
             Flow(L("role"),roles,limitScope,B("restrict",delegate { Decide("restrict"); }),B("reclaim",delegate { Send(new {op="reclaim"}); })),
             elevationLimits,
             Flow(B("approve",delegate { Decide("approve"); }),B("deny",delegate { Decide("deny"); }),
                  B("revoke",delegate { Decide("revoke"); }),B("revokeAll",delegate { Send(new {op="revokeAll"}); }),
                  B("shutdownHigh",delegate { Send(new {op="shutdownHigh"}); })));
    }
    string Limit(Row r,string key) {return S(r,key)==""?T("unlimited"):S(r,key);}
    void Decide(string op) {
        var r=Selected(requests);
        if(op!="restrict" && r==null) {feedback.Text=T("selectRequest");return;}
        string id=S(r,"requestId");
        if(op=="revoke" || op=="deny") { Send(new {op=op,id=id});return; }
        bool elevate=op=="approve" && S(r,"type")=="elevation";
        string limit=null;
        if(!elevate && limitScope.Checked) {
            limit=S(Selected(sessions),"session");
            if(limit==""){feedback.Text=T("selectSession");return;}
        }
        string role=levels[roles.SelectedIndex];
        string summary=T(op)+"    "+(op=="restrict"?T("control"):T(S(r,"type"))+"    "+S(r,"owner")+"\r\n"+id)+"\r\n";
        if(elevate) {
            summary+=S(r,"context")+"   "+S(Get(r,"target") as Row,"app")+"    PID "+S(Get(r,"target") as Row,"pid")+"\r\n"+
                T("read")+(inputAllowed.Checked?" + "+T("input"):"")+(windowAllowed.Checked?" + "+T("window"):"")+"\r\n"+
                T("seconds")+" "+(seconds.Value>0?seconds.Value.ToString():Limit(r,"durationSeconds"))+"     "+T("operations")+" "+(count.Value>0?count.Value.ToString():Limit(r,"maxOperations"))+
                (Flag(r,"needsUac")?"\r\n"+T("uac"):"");
        } else summary+=T("role")+"   "+roles.Text+"\r\n"+(limit??T("allSessions"))+"\r\n"+T("transfer");
        Ask(new {op=op,id=id,role=role,limit=limit,seconds=(int)seconds.Value,operations=(int)count.Value,
            input=inputAllowed.Checked,window=windowAllowed.Checked},summary);
    }
    void ShowRequest() {
        var r=Selected(requests);
        var abilities=Join(Get(r,"abilities"));
        elevationLimits.Visible=S(r,"type")=="elevation" && S(r,"state")=="pending";
        inputAllowed.Visible=abilities.Contains("input");
        windowAllowed.Visible=abilities.Contains("window");
        if(!abilities.Contains("input"))inputAllowed.Checked=false;
        if(!abilities.Contains("window"))windowAllowed.Checked=false;
        scope.Text=r==null?T("noRequests"):
            S(r,"requestId")+"    "+S(r,"code")+"    "+S(r,"session")+"\r\n"+
            (S(r,"type")=="elevation"?T("seconds")+" "+Limit(r,"durationSeconds")+"    "+T("operations")+" "+S(r,"used")+" / "+Limit(r,"maxOperations")+"     ":"")+S(r,"confirmation")+(Flag(r,"needsUac")?"    "+T("uac"):"")+"\r\n"+
            T("reason")+"    "+S(r,"reason");
    }
    void UpdateRequests() {
        var h=Get(state,"control") as Row;
        controller.Text=T("controller")+"    "+(S(h,"holder")==""?"—":S(h,"holder")+"   "+T(S(h,"role"))+"    "+S(h,"limit")+"    "+When(h,"expires"));
        Populate(requests,"requests","requestId",delegate(Row r) {
            return new[]{T(S(r,"type")),T(S(r,"state")=="active"?"granted":S(r,"state")),S(r,"context"),S(r,"owner"),S(Get(r,"target") as Row,"app"),
                S(r,"state")=="active"?When(r,"expires"):When(r,"requestExpires"),Join(Get(r,"abilities"))};
        });
        ShowRequest();
    }
}
