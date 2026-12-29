namespace CuaMux.Contracts;

// Activation is separate from general window changes and input.
public enum Ability { Read, Activate, Window, Input }
public enum NoticeMode { Off, First, Grant, Always }

public static class Permission
{
    public static bool Valid(Ability[] abilities) => abilities.Length is > 0 and <= 4 &&
        abilities.All(x=>Enum.IsDefined(x)) && abilities.Distinct().Count()==abilities.Length;

    public static bool Charge(StepResult step) =>
        step.Status==StepStatus.Completed || step.ReadSubmitted || step.Dispatch!=Dispatch.NotSent;

    public static Ability? Required(ActionKind action) => action switch
    {
        ActionKind.Wait => null,
        ActionKind.Tree or ActionKind.Probe or ActionKind.Capture or ActionKind.WaitFocus or ActionKind.WaitPointerInside
            or ActionKind.WaitChange or ActionKind.WaitStable => Ability.Read,
        ActionKind.Activate => Ability.Activate,
        ActionKind.Minimize or ActionKind.Restore or ActionKind.Maximize or ActionKind.Close
            or ActionKind.Resize or ActionKind.Move => Ability.Window,
        ActionKind.Type or ActionKind.Click or ActionKind.Press or ActionKind.SetValue
            or ActionKind.Drag or ActionKind.Scroll or ActionKind.ScrollControl or ActionKind.MovePointer or ActionKind.DoubleClick => Ability.Input,
        _ => throw new ProtocolException("UNSUPPORTED")
    };
}

// Never part of ClientCommand. Only sent over the authenticated Manager -> Broker channel.
public sealed record Permit(string Actor, string Session, string Match, Ability[] Abilities,
    int Operations, int Seconds) : IBody
{
    public void Validate()
    {
        Protocol.CheckId(Actor);
        Protocol.CheckId(Session);
        Protocol.CheckId(Match);
        Protocol.Require(Match.Length==64 && Permission.Valid(Abilities) &&
            Operations is > 0 and <= 100000 && Seconds is > 0 and <= 86400);
    }
}
