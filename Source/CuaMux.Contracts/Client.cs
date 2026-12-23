using System.Text.Json;

namespace CuaMux.Contracts;

// Client credentials are transport data. Never serialize them into a user-facing result.
public sealed record ClientOpen(string Owner, string Context, string? Name = null, string? Credential = null,
    bool InspectOnly = false,string? ResumeSession=null,string? ResumeKind=null) : IBody
{
    public void Validate()
    {
        Protocol.Require(!InspectOnly || Credential == null && ResumeKind==null);
        Protocol.Require(ResumeKind==null && ResumeSession==null ||
            ResumeKind is "manual" or "automatic" or "shared" && ResumeSession!=null && (ResumeKind=="shared")== (Credential==null));
        if(ResumeSession!=null) Protocol.CheckId(ResumeSession);
        Protocol.Require(!string.IsNullOrWhiteSpace(Owner) && Owner.Length <= 512 && !Owner.Any(char.IsControl));
        Protocol.Require(Context.Length is > 0 and <= 100 &&
            Context.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'), "INVALID_CONTEXT");
        Protocol.Require(Name == null || (Name.Length is > 0 and <= 80 && !Name.Any(char.IsControl)));
        if (Credential != null) Protocol.CheckId(Credential);
    }
    public override string ToString() => nameof(ClientOpen);
}

public sealed record ClientReady(string ActorId,string? Credential=null,string? ResumeMode=null,
    Dictionary<string,string>? Bindings=null) : IBody
{
    public void Validate()
    {
        Protocol.CheckId(ActorId);
        if (Credential != null) Protocol.CheckId(Credential);
    }
    public override string ToString() => nameof(ClientReady);
}

public enum CommandKind
{
    Start, Status, Doctor, Windows, Acquire, Info, Sessions, Heartbeat, Release,
    Shot, Tree, Snapshot, Click, Run, Task, Result, Pause, Resume, Emergency,
    Standby, Wake, Stop, Request, Requests, Confirm, Review, Withdraw, Reload,
    Find, Snapshots, Diff, Revoke, BrokerStop, Relinquish, Takeover, Notifications, Gui,
    WaitWindow, Element, History, Reserve, Bind, Rebind, Owner, Results, DropResult, ClearResults,
    DropSnapshot, ClearSnapshots, Tasks, Config, Restart, Launch, ClearQueue, Settings, Assist
}

public enum ApprovalKind { Management, Elevation, Reviewer, Operation }
public sealed record ClientCommand(CommandKind Action, string? Target = null, string? Session = null,
    int? LeaseSeconds = null, int TimeoutMs = 15000, string? Id = null, ClientStep[]? Steps = null,
    bool Queue = false, int? TtlSeconds = null, bool Foreground = false, bool Paged = false,
    int? Page = null, int Offset = 0, int? Count = null, string? Search = null, bool Regex = false,
    bool CaseSensitive = false, int Skip = 0, int? AfterSeconds = null, int? IdleSeconds = null,
    DateTimeOffset? At = null, bool Cancel = false, bool IncludeInput = false, int? Epoch = null,
    ApprovalKind? Kind = null, int? DurationSeconds = null, int? MaxOperations = null,
    bool Deny = false, bool Wait = false, long? ExpiresAtMs = null, bool All = false, ProbeMode? ProbeMode = null,
    string? Against = null, string? Role = null, string? Node = null, int? Depth = null,
    int? MaxChildren = null, int? ProcessId = null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool Elevated = false,
    Ability[]? Abilities = null, int? Version = null, NoticeMode? Notification = null, GuiMode? Gui=null,
    string? WindowId=null, string? Title=null, int? IntervalMs=null,
    string? ExactName=null, string? ExactValue=null, bool? Interactive=null, string[]? States=null,
    string? Element=null, string? Field=null, string? Projection=null, bool? Summary=null, bool? Paths=null,
    bool? IncludeCurrent=null, bool? Live=null, bool? WhenNoSessions=null, bool? ConfirmAction=null,
    string? Pending=null, string? InFlight=null, string? AutomationId=null, string[]? Actions=null,
    string? AgainstNode=null, bool? AllowMinimized=null, bool? Visible=null, bool? IncludeSelf=null,
    bool? NoWaitForOthers=null,bool? RejectNewTasks=null,bool? Now=null,bool? Mine=null,
    string? Approval=null,SettingEdit[]? Changes=null,string? Setting=null) : IBody
{
    public void Validate()
    {
        Protocol.Require(TimeoutMs is > 0 and <= Protocol.MaxTimeoutMs && ExpiresAtMs is null or > 0);
        Protocol.Require(Gui==null || Action==CommandKind.Start);
        if(Action==CommandKind.Gui)
        {
            Protocol.Require(Target is null or "show" or "hide" or "restart" or "exit" or "requests" or "status" or "view");
            Protocol.Require(Id==null || Target=="requests");
        }
        if (Session != null) Protocol.CheckId(Session);
        if (Id != null) Protocol.CheckId(Id);
        Protocol.Require(Target == null || (Target.Length is > 0 and <= 128 && !Target.Any(char.IsControl)));
        Protocol.Require(LeaseSeconds is null or (>= 1 and <= 86400) && TtlSeconds is null or (>= 1 and <= 3600));
        Protocol.Require(Queue || TtlSeconds == null);
        Protocol.Require(AllowMinimized==null && Visible==null || Action==CommandKind.WaitWindow);
        Protocol.Require(IncludeSelf==null && NoWaitForOthers==null && RejectNewTasks==null && Now==null ||
            Action==CommandKind.Stop && !Cancel && (Now!=true ||
                IncludeSelf==null && NoWaitForOthers==null && RejectNewTasks==null && WhenNoSessions==null &&
                AfterSeconds==null && IdleSeconds==null && At==null));
        Protocol.Require(Mine==null || Action is CommandKind.Pause or CommandKind.Resume or CommandKind.ClearQueue or CommandKind.History or CommandKind.Tasks);
        Protocol.Require(!(All && Mine==true) && (!(All || Mine==true) || Session==null));
        if(Approval!=null)
        {
            Protocol.CheckId(Approval);
            Protocol.Require(Action is CommandKind.Run or CommandKind.Click or CommandKind.Tree or CommandKind.Shot or CommandKind.Stop);
        }
        if(AgainstNode!=null) { Protocol.CheckId(AgainstNode); Protocol.Require(Action==CommandKind.Diff); }
        Protocol.Require(Setting==null || Setting is {Length:>0 and <=90} && Action is CommandKind.Settings or CommandKind.Assist);
        if(Changes!=null)
            Protocol.Require(Action is CommandKind.Settings or CommandKind.Assist &&
                Target is "apply" or "save" && Version>0 && Changes.Length is >0 and <=128 &&
                Changes.All(x=>x is {Key.Length:>0 and <=90,Value.Length:<=1024}) &&
                Changes.Select(x=>x.Key).Distinct().Count()==Changes.Length);
        ValidateTarget();
        ValidateRuntime();
        ValidateQuery();
        ValidateSteps();
        ValidateApproval();
    }

    private void ValidateTarget()
    {
        bool binding=Action is CommandKind.Bind or CommandKind.Rebind;
        Protocol.Require(ProbeMode == null || binding || Action == CommandKind.Acquire);
        Protocol.Require(!binding || Session!=null && WindowId!=null);
        Protocol.Require(Action!=CommandKind.Reserve || Session==null);
        if(Action==CommandKind.Launch)
            Protocol.Require(Target is {Length:>0 and <=64} && Target.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
                && Session==null && WindowId==null && ProcessId==null,"INVALID_APPLICATION");
        bool closing=Action==CommandKind.Run && Steps?.Any(s=>s?.Action==ActionKind.Close)==true;
        bool locate = closing || binding || Action is CommandKind.Launch or CommandKind.Windows or CommandKind.Acquire or CommandKind.WaitWindow;
        Protocol.Require(ProcessId == null || locate && ProcessId > 0);
        Protocol.Require(WindowId == null || locate && Target == null);
        if (WindowId != null) Protocol.CheckId(WindowId);
        Protocol.Require(Title == null || locate && !closing && (Target == null || Action==CommandKind.Launch) && Title.Length is > 0 and <= 1024);
        Protocol.Require(Action != CommandKind.WaitWindow || Target == null &&
            (Session!=null ? WindowId==null && Title==null && ProcessId==null : WindowId != null || Title != null || ProcessId != null));
        Protocol.Require(IntervalMs == null || Action is CommandKind.WaitWindow or CommandKind.Launch && IntervalMs is >= 20 and <= 10000);
        Protocol.Require(Target == null || Action is CommandKind.Launch or CommandKind.Acquire or CommandKind.Windows or CommandKind.Gui or CommandKind.Settings or CommandKind.Assist);
        Protocol.Require(!Elevated || binding || Action is CommandKind.Start or CommandKind.Acquire or CommandKind.Run
            or CommandKind.Tree or CommandKind.Shot or CommandKind.Click);
    }

    private void ValidateRuntime()
    {
        Protocol.Require(ConfirmAction==null || Action is CommandKind.Restart or CommandKind.Rebind or CommandKind.Launch);
        Protocol.Require(Action is not (CommandKind.Restart or CommandKind.Rebind or CommandKind.Launch) || ConfirmAction==true,"CONFIRM_REQUIRED");
        Protocol.Require(Action!=CommandKind.Restart || Epoch>=0,"STALE_STOP");
        Protocol.Require(Pending==null || Action==CommandKind.Pause && Pending is "hold" or "reject" or "cancel" or "drain");
        Protocol.Require(InFlight==null || Action==CommandKind.Pause && InFlight is "step" or "finish" or "cancel");
        Protocol.Require(Live==null || Action==CommandKind.Doctor);
        Protocol.Require(WhenNoSessions==null || Action==CommandKind.Stop && WhenNoSessions==true);
        int modes = (AfterSeconds.HasValue ? 1 : 0) + (IdleSeconds.HasValue ? 1 : 0) +
            (WhenNoSessions==true && IdleSeconds==null ? 1 : 0) + (At.HasValue ? 1 : 0) + (Cancel ? 1 : 0);
        Protocol.Require(modes == 0 || modes == 1 &&
            (Action == CommandKind.Stop || Action == CommandKind.Task && Cancel));
        Protocol.Require(AfterSeconds is null or (>= 1 and <= 2592000) &&
            IdleSeconds is null or (>= 1 and <= 2592000));
        Protocol.Require(!All || ((Action is CommandKind.Sessions or CommandKind.Release or CommandKind.History or CommandKind.Tasks or CommandKind.Pause or CommandKind.Resume or CommandKind.ClearQueue) && Session == null));
        Protocol.Require(!IncludeInput || Action == CommandKind.Resume);
    }

    private void ValidateQuery()
    {
        Protocol.Require(Summary==null && Paths==null || Action==CommandKind.Diff);
        Protocol.Require(Projection==null || Action is CommandKind.Element or CommandKind.Snapshot or CommandKind.Find);
        if(Projection!=null) Protocol.CheckId(Projection);
        Protocol.Require(IncludeCurrent==null || Action is CommandKind.DropSnapshot or CommandKind.ClearSnapshots);
        Protocol.Require(Action is not (CommandKind.DropResult or CommandKind.DropSnapshot) || Id!=null);
        Protocol.Require(Action is not (CommandKind.ClearResults or CommandKind.ClearSnapshots or CommandKind.Tasks) || Id==null);
        Protocol.Require(Action == CommandKind.Find || ExactName == null && ExactValue == null &&
            Interactive == null && States == null && AutomationId == null && Actions == null);
        Protocol.Require(AutomationId == null || AxNode.ValidAutomationId(AutomationId));
        Protocol.Require(Actions == null || Actions.Length is > 0 and <= AxNode.MaxActions && Actions.All(AxNode.ValidAction));
        Protocol.Require(ExactName is null or { Length: <= 4096 } && ExactValue is null or { Length: <= 4096 });
        if (States != null)
            Protocol.Require(States.Length is > 0 and <= 12 && States.All(x => x is "enabled" or "disabled"
                or "checked" or "unchecked" or "focused" or "selected" or "expanded" or "collapsed" or "readOnly"));
        Protocol.Require((Action == CommandKind.Element) == (Element != null));
        if (Element != null) Protocol.CheckId(Element);
        Protocol.Require(Field == null || (Element != null && Field is "name" or "value") ||
            (Action == CommandKind.Find && Search != null && Field is "name" or "value" or "automationId" or "actions"));
        Protocol.Require(Action != CommandKind.Element || Field != null || Count == null && Offset == 0);
        Protocol.Require(Against == null || Action == CommandKind.Diff);
        Protocol.Require(Action is CommandKind.Tree or CommandKind.Find or CommandKind.Snapshot ||
            Role == null && (Node == null || Action==CommandKind.Diff && AgainstNode!=null) && Depth == null && MaxChildren == null);
        Protocol.Require(Search == null || Action is CommandKind.Find or CommandKind.Result or CommandKind.Tree or CommandKind.Snapshot);
        Protocol.Require(Action != CommandKind.Tree || Id == null);
        if (Against != null) Protocol.CheckId(Against);
        if (Node != null) Protocol.CheckId(Node);
        Protocol.Require(Action != CommandKind.Diff || Against != null);
        Protocol.Require(Role is null or { Length: > 0 and <= 128 } && Depth is null or (>= 0 and <= 500) &&
            MaxChildren is null or (>= 1 and <= 1000));
        if (Action is CommandKind.Task or CommandKind.Result or CommandKind.Confirm or CommandKind.Review or CommandKind.Withdraw)
            Protocol.Require(Id != null);
        Protocol.Require(Page is null or > 0 && Offset >= 0 && Count is null or > 0 && Skip >= 0);
        Protocol.Require(Search is null or { Length: > 0 and <= 512 });
        Protocol.Require(!Regex || Search != null);
        Protocol.Require(Action != CommandKind.Result || Search == null || Page != null || (Offset == 0 && Count == null));
        Protocol.Require(!Paged || Action is CommandKind.Windows or CommandKind.Info or CommandKind.Sessions
            or CommandKind.Gui or CommandKind.Status or CommandKind.Doctor or CommandKind.Run or CommandKind.Find or CommandKind.Diff or CommandKind.Snapshot
            or CommandKind.Config or CommandKind.Tasks or CommandKind.Owner);
    }

    private void ValidateSteps()
    {
        Protocol.Require(!Queue || Action is CommandKind.Run or CommandKind.Click or CommandKind.Tree or CommandKind.Shot);
        Protocol.Require(Action == CommandKind.Run ? Steps is { Length: > 0 and <= Protocol.MaxSteps } : Steps == null);
        if (Steps != null)
        {
            Protocol.Require(Steps.All(x => x != null));
            foreach (var step in Steps) step.Validate();
        }
        Protocol.Require(!Foreground || Action == CommandKind.Click);
        Protocol.Require(Action != CommandKind.Run || !Paged || Steps!.All(s => s.Action != ActionKind.Capture));
    }

    private void ValidateApproval()
    {
        Protocol.Require(DurationSeconds is null or (>= 1 and <= 86400) &&
            MaxOperations is null or (>= 1 and <= 100000));
        Protocol.Require(Action != CommandKind.Request || Kind is not (null or ApprovalKind.Operation));
        Protocol.Require(Abilities == null || (Action==CommandKind.Request && Kind==ApprovalKind.Elevation ||
            Action==CommandKind.Review) && Permission.Valid(Abilities));
        Protocol.Require(Version == null || Version > 0 && Action is CommandKind.Confirm or CommandKind.Review
            or CommandKind.Withdraw or CommandKind.Revoke or CommandKind.Settings or CommandKind.Assist);
        Protocol.Require(Action!=CommandKind.Revoke || Id!=null);
        Protocol.Require(Notification==null || Action==CommandKind.Notifications);
        Protocol.Require(Action is CommandKind.Request or CommandKind.Review ||
            (DurationSeconds==null && MaxOperations==null));
        Protocol.Require(!Wait || Action == CommandKind.Requests);
        Protocol.Require(!Deny || Action == CommandKind.Review);
    }
}

public sealed record ClientReply(bool Ok, string Code, JsonElement? Data = null, Attachment? Attachment = null,
    string? ScreenshotFolder=null) : IBody
{
    public static ClientReply Done<T>(T data) => new(true, "OK", Wire.Value(data));
    public static ClientReply Error(string code) => new(false, code);
    public void Validate()
    {
        Protocol.CheckId(Code);
        Attachment?.Validate();
        Protocol.Require(Ok || Attachment == null);
        Protocol.Require(ScreenshotFolder==null || Attachment!=null && Path.IsPathFullyQualified(ScreenshotFolder));
    }
}
