namespace CuaMux.Contracts;

public enum ActionKind
{
    Click, Wait, Capture, Tree, Probe, Press, Type, SetValue, Scroll, Drag,
    Activate, Minimize, Maximize, Restore, Move, Resize, Close, ScrollControl, KeyDown, KeyUp, MouseDown, MouseUp,
    WaitFocus, WaitPointerInside, WaitChange, WaitStable, MovePointer, DoubleClick
}

public sealed record ClientStep(ActionKind Action, int? DelayMs = null, bool Foreground = false,
    string? Snapshot = null, string? Element = null, string? Frame = null, double? X = null, double? Y = null,
    double? ToX = null, double? ToY = null, int? Width = null, int? Height = null, int? DurationMs = null,
    string? Key = null, string[]? Modifiers = null, string? Text = null, string? Button = null,
    string? Direction = null, int? Amount = null, int[]? Region = null, int? MaxDimension = null,
    int? IntervalMs = null, int? Samples = null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool WaitForFocus = false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool WaitForPointerInside = false, string? Space = null, string? Format = null, int? Quality = null, bool? Cursor = null, int? FrameMaxAgeSeconds=null) : IBody
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Coordinate => Action is ActionKind.Scroll or ActionKind.Drag or ActionKind.DoubleClick or ActionKind.MovePointer ||
        Action==ActionKind.Click && X!=null;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool VisualWait => Action is ActionKind.WaitChange or ActionKind.WaitStable;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ConditionalWait => VisualWait || Action is ActionKind.WaitFocus or ActionKind.WaitPointerInside;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Guarded => Foreground || WaitForFocus || WaitForPointerInside;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Writes => !ConditionalWait && Action is not (ActionKind.Capture or ActionKind.Wait or ActionKind.Tree or ActionKind.Probe);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Unsupported => Action is ActionKind.ScrollControl or ActionKind.KeyDown or ActionKind.KeyUp
        or ActionKind.MouseDown or ActionKind.MouseUp
        || Action==ActionKind.MovePointer && !Foreground
        || Action==ActionKind.DoubleClick && Modifiers!=null
        || Action==ActionKind.Click && Modifiers!=null &&
            (!Foreground || !Coordinate || Button is not (null or "left") || Modifiers is not ["ctrl"]);

    public void Validate()
    {
        Protocol.Require(Action == ActionKind.Wait ? DelayMs is > 0 and <= Protocol.MaxTimeoutMs : DelayMs == null);
        Protocol.Require(!Foreground || Action is ActionKind.Click or ActionKind.Press or ActionKind.Type
            or ActionKind.Drag or ActionKind.Scroll or ActionKind.MovePointer or ActionKind.DoubleClick);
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
            Protocol.Require(Action is ActionKind.Click or ActionKind.Scroll or ActionKind.Drag or ActionKind.MovePointer or ActionKind.DoubleClick);
        }
        Protocol.Require((X==null)==(Y==null) && (X!=null)==(Action==ActionKind.Move || Coordinate));
        Protocol.Require(FrameMaxAgeSeconds==null || Action==ActionKind.Capture && FrameMaxAgeSeconds is >=0 and <=86400);
        Protocol.Require(!Coordinate || Element==null);
        Protocol.Require(Frame==null || Coordinate);
        Protocol.Require(Space==null || Coordinate && Space is "screenshot" or "screen" or "window" or "normalized" or "client");
        Protocol.Require(!Coordinate || Frame!=null || Space is "screen" or "window" or "client" or "normalized","FRAME_REQUIRED");
        if(X.HasValue) FrameGeometry.Validate(X.Value,Y!.Value,Action==ActionKind.Move?"screen":Space);
        Protocol.Require(Action == ActionKind.Drag
            ? ToX!=null && ToY!=null && DurationMs is null or (>= 0 and <= 10000)
            : ToX == null && ToY == null && DurationMs == null);
        if(ToX.HasValue) FrameGeometry.Validate(ToX.Value,ToY!.Value,Space);
        Protocol.Require(Action == ActionKind.Resize
            ? Width is >= 1 and <= 32768 && Height is >= 1 and <= 32768 : Width == null && Height == null);
        Protocol.Require(Action == ActionKind.Scroll
            ? Direction is "up" or "down" or "left" or "right" && Amount is null or (>= 1 and <= 50)
            : Direction == null && Amount == null);
        Protocol.Require(Button == null || Action is ActionKind.Click or ActionKind.Drag &&
            Element == null && Button is "left" or "middle" or "right");
        Protocol.Require(Action == ActionKind.Press
            ? Key is { Length: > 0 and <= 32 } && Key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            : Key == null);
        if (Modifiers != null) Protocol.Require(Action is ActionKind.Press or ActionKind.Click or ActionKind.DoubleClick && Modifiers.Length is > 0 and <= 4 &&
            Modifiers.Distinct().Count() == Modifiers.Length && Modifiers.All(x => x is "ctrl" or "shift" or "alt" or "win"));
        Protocol.Require(Action is ActionKind.SetValue or ActionKind.Type ? Text is { Length: <= 8192 } : Text == null);
        Protocol.Require(Action != ActionKind.SetValue || Element != null);
        Protocol.Require(!Guarded || Action is ActionKind.Click or ActionKind.Press or ActionKind.Type
            or ActionKind.Drag or ActionKind.Scroll or ActionKind.MovePointer or ActionKind.DoubleClick or ActionKind.SetValue);
        Protocol.Require(IntervalMs == null || (ConditionalWait || Guarded) && IntervalMs is >= 20 and <= 10000);
        Protocol.Require(Samples == null || Action == ActionKind.WaitStable && Samples is >= 2 and <= 100);
        Protocol.Require(Region == null || (Action == ActionKind.Capture || VisualWait) && Region is [>= 0, >= 0, > 0, > 0]);
        Protocol.Require(Format==null || Action==ActionKind.Capture && Format is "png" or "jpeg");
        Protocol.Require(Cursor==null || Action==ActionKind.Capture);
        Protocol.Require(Quality==null || Format=="jpeg" && Quality is >=1 and <=100);
        Protocol.Require(MaxDimension == null || Action == ActionKind.Capture && MaxDimension is >= 32 and <= 8192);
    }
}
