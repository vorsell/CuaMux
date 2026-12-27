namespace CuaMux.Contracts;

// Panel commands only travel on the private, PID-bound child connection.
// Neither role nor approval source is supplied by the caller.
public enum GuiMode { Off,Tray,Window }
public enum PanelAction
{
    Presence,Show,Hide,Exit,Notification,Delivered,Preferences,Pause,Resume,Emergency,Recover,Release,
    Approve,Deny,Revoke,Grant,Unassign,StartBroker,StopBroker,Standby,Wake,Plan,Idle,CancelPlan,Shutdown,
    RestartPanel,RestartManager,SaveSettings,ApplySettings,RefreshSettings,PreviewSound,SaveGroups,StopAssist,PreviewGroups
}

public sealed record PanelCommand(PanelAction Action,string? Id=null,int? Version=null,string? Session=null,
    int? Seconds=null,int? Operations=null,Ability[]? Abilities=null,string[]? Rights=null,
    string? Language=null,string? Theme=null,bool Focused=false,bool Visible=false,bool TrayReady=false,
    string? Page=null,long? Notice=null,int? Epoch=null,bool IncludeInput=false,SettingEdit[]? Changes=null,
    GroupDocument? Groups=null,GroupGrant? Selection=null,int? GroupVersion=null,AcceptedChange[]? Expand=null) : IBody
{
    public void Validate()
    {
        if(Id!=null) Protocol.CheckId(Id);
        if(Action==PanelAction.PreviewSound)
            Protocol.Require(Id is "notification" or "emergencyStop" or "resume" or "warning","INVALID_CUE");
        if(Session!=null) Protocol.CheckId(Session);
        Protocol.Require(Seconds is null or >=1 and <=2592000 && Operations is null or >=1 and <=100000);
        if(Action is PanelAction.Approve or PanelAction.Deny or PanelAction.Revoke or PanelAction.Unassign or PanelAction.Grant or PanelAction.StopAssist)
            Protocol.Require(Id!=null && Version>=0);
        Protocol.Require((Groups!=null)==(Action is PanelAction.SaveGroups or PanelAction.PreviewGroups));
        Protocol.Require(Expand==null || Action==PanelAction.SaveGroups && Expand.Length<=512 && Expand.All(x=>x!=null));
        if(Selection!=null)
        {
            Protocol.Require(Action==PanelAction.Grant && GroupVersion>0 && Rights==null && Selection.Scopes is {Length:>0 and <=64} &&
                Selection.Scopes.All(x=>x!=null && x.Id!=null && x.Seconds is null or >=1 and <=2592000 &&
                    (!x.Keep || Selection.Adjust && x.Session==null && x.Seconds==null)));
        }
        if(Action==PanelAction.Grant && Selection==null)
            Protocol.Require(Rights is {Length:>0 and <=7} && Rights.All(x=>x is "Read" or "Sessions" or
                "Runtime" or "Review" or "Stop" or "Resume" or "Gui") && Rights.Distinct().Count()==Rights.Length);
        if(Action==PanelAction.Preferences) Protocol.Require(LanguageId.Valid(Language) && Theme is "system" or "light" or "dark");
        if(Action==PanelAction.Release) Protocol.Require(Session!=null);
        if(Action is PanelAction.Plan or PanelAction.Idle) Protocol.Require(Seconds!=null);
        if(Action is PanelAction.Recover or PanelAction.RestartManager) Protocol.Require(Epoch>=0);
        if(Action==PanelAction.Notification) Protocol.Require(Notice>0);
        if(Page!=null) Protocol.Require(Page is "sessions" or "permissions" or "runtime" or "settings");
        if(Action is PanelAction.ApplySettings or PanelAction.SaveSettings)
        {
            Protocol.Require(Version>0 && Changes is {Length:>0 and <=128} &&
                Changes.All(x=>x is {Key.Length:>0 and <=90,Value.Length:<=1024}) &&
                Changes.Select(x=>x.Key).Distinct(StringComparer.Ordinal).Count()==Changes.Length);
        }
        else Protocol.Require(Changes==null);
    }
}

public sealed record PanelSession(string Id,string Actor,string Owner,string Context,string Target,int Pid,
    string Level,string Probe,long Expires,bool Paused,bool Granted);
public sealed record PanelTicket(string Id,string Actor,string Owner,string Target,string Kind,string Mode,
    string State,int Version,long Until,int Duration,int Operations,int Remaining,Ability[] Abilities);
public sealed record PanelActor(string Id,string Name,string[] Rights,int Version,long Until,bool Reviewer,
    string? Session=null,string? Profile=null,GrantedItem[]? Items=null);
public sealed record PanelRuntime(bool Simulated,bool Executor,bool Broker,bool ElevatedExecutor,bool Starting,
    bool Listener,bool Hook,string Source,string Coverage,bool Paused,bool Stopped,bool Confirmed,int Epoch,
    bool Locked,int Active,int Queued,int IdleSeconds,bool Exclusive,bool CanStartBroker,bool Audit,
    bool CheckTarget,long? ShutdownAt=null,int? IdlePlan=null,bool StopFault=false,
    long? IdleDeadline=null,int ExecutorIdleSeconds=60,bool Pinned=false,
    string StopHotkey="Ctrl+F10",bool HotkeyEnabled=false,bool HotkeySwitching=false,bool Preparing=false);
public sealed record PanelView(PanelSession[] Sessions,PanelTicket[] Tickets,PanelActor[] Actors,PanelRuntime Runtime);
// Sound is issued once at the source. Only Windows banners need a panel.
public sealed record PanelNotice(long Serial,int Count);
public sealed record PanelState(GuiMode Mode,long Revision,string Page,bool Focus,string Language,string Theme,
    PanelView View,PanelNotice? Notice=null,string? Request=null,PanelSettings? Settings=null,PanelGroups? Groups=null,PanelGuide? Guide=null);
public sealed record PanelFrame(Scope Scope,Attachment Payload);
// Missing projection means "not available", never "no changes".
public sealed record GroupImpact(string Actor,int Version,GrantedItem[] Lost,GrantedItem[] Changed,GrantedItem[] Optional);
public sealed record PanelReceipt(string Code,GroupImpact[]? Projection=null) : IBody
{
    public void Validate()=>Protocol.CheckId(Code);
}
