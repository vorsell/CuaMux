using CuaMux.Platform;
using CuaMux.Contracts;

namespace CuaMux.Manager;

public enum IdleMode { Auto, Standby, KeepAlive, Exit }
public enum ReviewMode { TwoStep, Reviewer, Dialog, Direct }
public enum ResumeMode { Automatic, Manual, Shared }
public enum FrameMode { Loose, Strict, Custom }
public enum ActionPolicy { Direct, TwoStep, Reviewer, Dialog, Deny }

public sealed record IdentitySettings(ResumeMode ResumeMode=ResumeMode.Automatic,bool RevokePrivilegedOnResume=true);
public sealed record FrameRequirements(bool Screen=false,bool Window=false,bool Client=false,bool Normalized=false);
public sealed record InputSettings
{
    public FrameMode FrameMode { get; init; }
    public FrameRequirements RequireFrame { get; init; }=new();
    public int FrameMaxAgeSeconds { get; init; }
    public bool Requires(string? space)=>space is null or "screenshot" || FrameMode==FrameMode.Strict ||
        FrameMode==FrameMode.Custom && (space switch
        {
            "window"=>RequireFrame.Window,"client"=>RequireFrame.Client,
            "screen"=>RequireFrame.Screen,"normalized"=>RequireFrame.Normalized,_=>true
        });
}
public sealed record WaitSettings(bool RequireNotMinimized=true);
public sealed record BatchSettings(int MaxSteps=32,int MaxCaptures=4,int MaxTotalMiB=4);
public enum StopPolicy { Retain, Revoke, ShutdownBroker }

public sealed record QueueSettings(int MaxTotal = 128, int MaxPerSession = 16, int TtlSeconds = 60,
    int ResultSeconds = 300, int ResultMiB = 8);
public sealed record ResultSettings(int PageChars = 4000, int MaxResults = 8, int CacheSeconds = 300, int CacheMiB = 64);
public sealed record SoundSettings(bool Enabled=true, bool EmergencyStop=true, bool Resume=true,
    bool Warning=true, bool RespectQuiet=true);
public sealed record ReminderSettings(bool Windows = true, bool Sound = true, int ReviewerDelaySeconds = 5,
    int IntervalSeconds = 10, int RepeatSeconds = 0, bool NotifyWhenFocused = false,
    bool AutoShow = false, bool AutoFocus = false);
public sealed record RequestSettings(int TimeoutSeconds = 120, ReviewMode Management = ReviewMode.TwoStep,
    ReviewMode Elevation = ReviewMode.Dialog, int ReviewerWaitSeconds = 10, ActionPolicy Operation=ActionPolicy.Direct);
public sealed record GrantSettings(int DefaultDurationSeconds = 300, int DefaultMaxOperations = 10)
{
    public Ability[] DefaultAbilities { get; init; } = [Ability.Read];
    public Ability[] AllowedAbilities { get; init; } = [Ability.Read,Ability.Activate];
    public int MaxSeconds { get; init; } = 86400;
    public int MaxOperations { get; init; } = 100000;
}
public sealed record ManagementSettings(int LeaseSeconds=0, bool RenewOnActivity=true, int TakeoverIdleSeconds=1800,
    bool ExclusiveSessions=false, bool InitialReviewer=false, bool AllowStop=true, bool AllowResume=true,
    bool SessionStop=false, bool SessionResume=false);
public sealed record ElevationSettings
{
    public bool Enabled { get; init; } = true;
    public bool AllowPrestart { get; init; } = true;
    public int BrokerSeconds { get; init; }
    public int ExecutorIdleSeconds { get; init; } = 60;
    public NoticeMode Notification { get; init; } = NoticeMode.Grant;
    public NoticeMode MinimumNotification { get; init; }
    public bool NotifyStartup { get; init; } = true;
    public GrantSettings Grant { get; init; } = new();
}
public sealed record AuditSettings(int RetentionDays = 30, int MaxFileMiB = 16, int MaxTotalMiB = 256);
public sealed record DesktopSettings(string? Library = null, ProbeMode ProbeMode = ProbeMode.Async,
    int ProbeWaitMs = 200, int ProbeTimeoutMs = 8000, int Snapshots = 5, int CacheMiB = 64, int SnapshotIdleSeconds = 300);
public sealed record GuiSettings(GuiMode Startup=GuiMode.Off,string Language="zh",string Theme="system",
    int RestartLimit=2,bool AllowShow=true);
public sealed record Settings
{
    public IdentitySettings Identity { get; init; }=new();
    public InputSettings Input { get; init; }=new();
    public WaitSettings Wait { get; init; }=new();
    public BatchSettings Batch { get; init; }=new();
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.Never)]
    public Dictionary<string,ActionPolicy>? OperationRules { get; init; }
    public GuiSettings Gui { get; init; }=new();
    public DesktopSettings Desktop { get; init; } = new();
    public int LeaseSeconds { get; init; } = 900;
    public int StartupSeconds { get; init; } = 14;
    public int IdleSeconds { get; init; } = 60;
    public int ExecutorIdleSeconds { get; init; } = 60;
    public string LogsDirectory { get; init; } = "Logs";
    public string ScreenshotsDirectory { get; init; } = "Screenshots";
    public IdleMode IdleAction { get; init; } = IdleMode.Auto;
    public int ChainSeconds { get; init; } = 5;
    public ManagementSettings Management { get; init; } = new();
    public bool AutoAssign { get; init; } = true;
    public EmergencyStopSettings EmergencyStop { get; init; } = new();
    public StopPolicy StopPolicy { get; init; } = StopPolicy.Retain;
    public QueueSettings Queue { get; init; } = new();
    public ResultSettings Results { get; init; } = new();
    public SoundSettings Sounds { get; init; } = new();
    public ReminderSettings ApprovalNotification { get; init; } = new();
    public RequestSettings Requests { get; init; } = new();
    public ElevationSettings Elevation { get; init; } = new();
    public AuditSettings Audit { get; init; } = new();

    public static Settings Load(string path)
    {
        if (!File.Exists(path)) return new();
        var settings = Wire.Decode<Settings>(File.ReadAllBytes(path));
        settings.Validate();
        return settings;
    }

    public void Validate()
    {
        Protocol.Require(Batch is {MaxSteps: >=1 and <=Protocol.MaxSteps,MaxCaptures:>=1 and <=Protocol.MaxSteps,
            MaxTotalMiB:>=1 and <=4} && Input is {FrameMaxAgeSeconds:>=0 and <=86400, RequireFrame:not null}
            && Identity!=null && Wait!=null,"INVALID_CONFIG");
        if(OperationRules!=null) OperationPolicy.Validate(OperationRules);
        Protocol.Require(ExecutorIdleSeconds is >=0 and <=2592000, "INVALID_CONFIG");
        StoragePaths.Check(LogsDirectory);
        StoragePaths.Check(ScreenshotsDirectory);
        Protocol.Require(EmergencyStop is { Hotkey.Length: >0 and <=64 },"INVALID_CONFIG");
        StopKey.Parse(EmergencyStop!.Hotkey);
        Protocol.Require(Sounds!=null,"INVALID_CONFIG");
        Protocol.Require(Gui is { Theme:"system" or "dark" or "light",
            RestartLimit:>=0 and <=5 } && LanguageId.Valid(Gui.Language),"INVALID_CONFIG");
        var grant=Elevation.Grant;
        Protocol.Require(Elevation.BrokerSeconds is >=0 and <=2592000 &&
            Elevation.ExecutorIdleSeconds is >=1 and <=86400 &&
            Management.LeaseSeconds is >=0 and <=2592000 && Management.TakeoverIdleSeconds is >=0 and <=2592000 &&
            Permission.Valid(grant.DefaultAbilities) && Permission.Valid(grant.AllowedAbilities) &&
            grant.DefaultAbilities.All(grant.AllowedAbilities.Contains) &&
            grant.MaxSeconds>=grant.DefaultDurationSeconds && grant.MaxSeconds<=86400 &&
            grant.MaxOperations>=grant.DefaultMaxOperations && grant.MaxOperations<=100000, "INVALID_CONFIG");
        Protocol.Require(Desktop is { SnapshotIdleSeconds: >=0 and <=86400, Snapshots: >= 1 and <= 16, CacheMiB: >= 1 and <= 512,
            ProbeWaitMs: >= 0 and <= 1000, ProbeTimeoutMs: >= 100 and <= 60000 } &&
            (Desktop.Library == null || Desktop.Library.Length<=1024 && Path.IsPathFullyQualified(Desktop.Library) &&
                !Desktop.Library.Any(char.IsControl)),
            "INVALID_CONFIG");
        Protocol.Require(LeaseSeconds is >= 1 and <= 86400 && StartupSeconds is >= 1 and <= 120 &&
            IdleSeconds is >= 1 and <= 2592000 && ChainSeconds is >= 0 and <= 60 &&
            Queue.MaxTotal is >= 1 and <= 1024 && Queue.MaxPerSession is >= 1 and <= 1024 &&
            Queue.TtlSeconds is >= 1 and <= 3600 && Queue.ResultSeconds is >= 1 and <= 3600 &&
            Queue.ResultMiB is >= 1 and <= 256 && Results.PageChars is >= 1 and <= 16000 &&
            Results.MaxResults is >= 1 and <= 64 && Results.CacheSeconds is >= 1 and <= 86400 &&
            Results.CacheMiB is >= 1 and <= 512 && Requests.TimeoutSeconds is >= 5 and <= 600 &&
            Requests.ReviewerWaitSeconds is >= 0 and <= 600 &&
            Elevation.Grant.DefaultDurationSeconds is >= 1 and <= 86400 &&
            Elevation.Grant.DefaultMaxOperations is >= 1 and <= 100000 &&
            ApprovalNotification is { ReviewerDelaySeconds: >= 0 and <= 600, IntervalSeconds: >= 1 and <= 3600,
                RepeatSeconds: >= 0 and <= 3600 } && Audit.RetentionDays is >= 1 and <= 3650 &&
            Audit.MaxFileMiB is >= 1 and <= 1024 && Audit.MaxTotalMiB >= Audit.MaxFileMiB &&
            Audit.MaxTotalMiB <= 8192, "INVALID_CONFIG");
    }
}
