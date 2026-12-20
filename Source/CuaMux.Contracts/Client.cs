using System.Text.Json;

namespace CuaMux.Contracts;

// Client credentials are transport data. Never serialize them into a user-facing result.
public sealed record ClientOpen(string Owner, string Context, string? Name = null, string? Credential = null,
    bool InspectOnly = false) : IBody
{
    public void Validate()
    {
        Protocol.Require(!InspectOnly || Credential == null);
        Protocol.Require(!string.IsNullOrWhiteSpace(Owner) && Owner.Length <= 512 && !Owner.Any(char.IsControl));
        Protocol.Require(Context.Length is > 0 and <= 100 &&
            Context.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'), "INVALID_CONTEXT");
        Protocol.Require(Name == null || (Name.Length is > 0 and <= 80 && !Name.Any(char.IsControl)));
        if (Credential != null) Protocol.CheckId(Credential);
    }
    public override string ToString() => nameof(ClientOpen);
}

public sealed record ClientReady(string ActorId, string? Credential = null) : IBody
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
    Find, Snapshots, Diff, Revoke, BrokerStop, Relinquish, Takeover, Notifications, Gui
}

public enum ActionKind
{
    Click, Wait, Capture, Tree, Probe, Press, Type, SetValue, Scroll, Drag,
    Activate, Minimize, Maximize, Restore, Move, Resize, Close, ScrollControl, KeyDown, KeyUp, MouseDown, MouseUp
}

public sealed record ClientStep(ActionKind Action, int? DelayMs = null, bool Foreground = false,
    string? Snapshot = null, string? Element = null, string? Frame = null, int? X = null, int? Y = null,
    int? ToX = null, int? ToY = null, int? Width = null, int? Height = null, int? DurationMs = null,
    string? Key = null, string[]? Modifiers = null, string? Text = null, string? Button = null,
    string? Direction = null, int? Amount = null, int[]? Region = null, int? MaxDimension = null) : IBody
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Writes => Action is not (ActionKind.Capture or ActionKind.Wait or ActionKind.Tree or ActionKind.Probe);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Unsupported => Action is ActionKind.ScrollControl or ActionKind.KeyDown or ActionKind.KeyUp
        or ActionKind.MouseDown or ActionKind.MouseUp;

    public void Validate()
    {
        Protocol.Require(Action == ActionKind.Wait ? DelayMs is > 0 and <= Protocol.MaxTimeoutMs : DelayMs == null);
        Protocol.Require(!Foreground || Action is ActionKind.Click or ActionKind.Press or ActionKind.Type
            or ActionKind.Drag or ActionKind.Scroll);
        Protocol.Require((Snapshot == null) == (Element == null));
        if (Snapshot != null)
        {
            Protocol.CheckId(Snapshot);
            Protocol.CheckId(Element);
            Protocol.Require(Frame == null && Action is ActionKind.Click or ActionKind.SetValue or ActionKind.Press
                or ActionKind.Type or ActionKind.ScrollControl);
        }
        if (Frame != null)
        {
            Protocol.CheckId(Frame);
            Protocol.Require(Action is ActionKind.Click or ActionKind.Scroll or ActionKind.Drag);
        }
        Protocol.Require((X == null) == (Y == null) && (X != null) == (Action == ActionKind.Move || Frame != null));
        Protocol.Require(X is null or (>= -131072 and <= 131072) && Y is null or (>= -131072 and <= 131072));
        if (Frame != null) Protocol.Require(X >= 0 && Y >= 0);
        Protocol.Require(Action == ActionKind.Drag
            ? Frame != null && ToX >= 0 && ToY >= 0 && DurationMs is null or (>= 0 and <= 10000)
            : ToX == null && ToY == null && DurationMs == null);
        Protocol.Require(Action == ActionKind.Resize
            ? Width is >= 1 and <= 32768 && Height is >= 1 and <= 32768 : Width == null && Height == null);
        Protocol.Require(Action == ActionKind.Scroll
            ? Frame != null && Direction is "up" or "down" or "left" or "right" && Amount is null or (>= 1 and <= 50)
            : Direction == null && Amount == null);
        Protocol.Require(Button == null || Action is ActionKind.Click or ActionKind.Drag &&
            Element == null && Button is "left" or "middle" or "right");
        Protocol.Require(Action == ActionKind.Press
            ? Key is { Length: > 0 and <= 32 } && Key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            : Key == null);
        if (Modifiers != null) Protocol.Require(Action == ActionKind.Press && Modifiers.Length is > 0 and <= 4 &&
            Modifiers.Distinct().Count() == Modifiers.Length && Modifiers.All(x => x is "ctrl" or "shift" or "alt" or "win"));
        Protocol.Require(Action is ActionKind.SetValue or ActionKind.Type ? Text is { Length: <= 8192 } : Text == null);
        Protocol.Require(Action != ActionKind.SetValue || Element != null);
        Protocol.Require(Region == null || Action == ActionKind.Capture && Region is [>= 0, >= 0, > 0, > 0]);
        Protocol.Require(MaxDimension == null || Action == ActionKind.Capture && MaxDimension is >= 32 and <= 8192);
    }
}

public enum ApprovalKind { Management, Elevation, Reviewer }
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
    Ability[]? Abilities = null, int? Version = null, NoticeMode? Notification = null, GuiMode? Gui=null) : IBody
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
        Protocol.Require(ProbeMode == null || Action == CommandKind.Acquire);
        Protocol.Require(ProcessId == null || ProcessId > 0 && Action is CommandKind.Windows or CommandKind.Acquire);
        if (Against != null) Protocol.CheckId(Against);
        if (Node != null) Protocol.CheckId(Node);
        Protocol.Require(Action != CommandKind.Diff || Against != null);
        Protocol.Require(Role is null or { Length: > 0 and <= 128 } && Depth is null or (>= 0 and <= 500) &&
            MaxChildren is null or (>= 1 and <= 1000));
        Protocol.Require(!Queue || Action is CommandKind.Run or CommandKind.Click or CommandKind.Tree or CommandKind.Shot);
        Protocol.Require(Action == CommandKind.Run ? Steps is { Length: > 0 and <= Protocol.MaxSteps } : Steps == null);
        if (Steps != null)
        {
            Protocol.Require(Steps.All(x => x != null) && Steps.Count(x => x.Action == ActionKind.Capture) <= 1);
            foreach (var step in Steps) step.Validate();
        }
        if (Action is CommandKind.Task or CommandKind.Result or CommandKind.Confirm or CommandKind.Review or CommandKind.Withdraw)
            Protocol.Require(Id != null);
        Protocol.Require(Page is null or > 0 && Offset >= 0 && Count is null or > 0 && Skip >= 0);
        Protocol.Require(Search is null or { Length: > 0 and <= 512 });
        Protocol.Require(!Regex || Search != null);
        Protocol.Require(Action == CommandKind.Find || Search == null || Page != null || (Offset == 0 && Count == null));
        Protocol.Require(!Paged || Action is CommandKind.Windows or CommandKind.Info or CommandKind.Sessions
            or CommandKind.Gui or CommandKind.Status or CommandKind.Doctor or CommandKind.Run or CommandKind.Find or CommandKind.Diff or CommandKind.Snapshot);
        int modes = (AfterSeconds.HasValue ? 1 : 0) + (IdleSeconds.HasValue ? 1 : 0) +
            (At.HasValue ? 1 : 0) + (Cancel ? 1 : 0);
        Protocol.Require(modes == 0 || modes == 1 &&
            (Action == CommandKind.Stop || Action == CommandKind.Task && Cancel));
        Protocol.Require(AfterSeconds is null or (>= 1 and <= 2592000) &&
            IdleSeconds is null or (>= 1 and <= 2592000));
        Protocol.Require(DurationSeconds is null or (>= 1 and <= 86400) &&
            MaxOperations is null or (>= 1 and <= 100000));
        Protocol.Require(Action != CommandKind.Request || Kind != null);
        Protocol.Require(!Elevated || Action is CommandKind.Start or CommandKind.Acquire or CommandKind.Run
            or CommandKind.Tree or CommandKind.Shot or CommandKind.Click);
        Protocol.Require(Abilities == null || (Action==CommandKind.Request && Kind==ApprovalKind.Elevation ||
            Action==CommandKind.Review) && Permission.Valid(Abilities));
        Protocol.Require(Version == null || Version > 0 && Action is CommandKind.Confirm or CommandKind.Review
            or CommandKind.Withdraw or CommandKind.Revoke);
        Protocol.Require(Action!=CommandKind.Revoke || Id!=null);
        Protocol.Require(Notification==null || Action==CommandKind.Notifications);
        Protocol.Require(Action is CommandKind.Request or CommandKind.Review ||
            (DurationSeconds==null && MaxOperations==null));
        Protocol.Require(!Wait || Action == CommandKind.Requests);
        Protocol.Require(!All || ((Action is CommandKind.Sessions or CommandKind.Release) && Session == null));
        Protocol.Require(!Foreground || Action == CommandKind.Click);
        Protocol.Require(!Deny || Action == CommandKind.Review);
        Protocol.Require(!IncludeInput || Action == CommandKind.Resume);
        Protocol.Require(Action != CommandKind.Run || !Paged || Steps!.All(s => s.Action != ActionKind.Capture));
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
