namespace CuaMux.Contracts;

public enum ControlKind { Cancel, Stop, Resume, Health }
public enum ControlState { Accepted, Finished, Stopped, Running, Stale }

public sealed record Control(Scope Scope, int StopEpoch, ControlKind Action,
    string? RequestId = null) : IBody
{
    public void Validate()
    {
        Scope.Validate();
        Protocol.Require(StopEpoch >= 0 && (Action == ControlKind.Cancel) == (RequestId != null));
        if (RequestId != null) Protocol.Sequence(RequestId);
    }
}

public sealed record Ack(Scope Scope, int StopEpoch, ControlState State, int Active) : IBody
{
    public void Validate()
    {
        Scope.Validate();
        Protocol.Require(StopEpoch >= 0 && Active is >= 0 and <= Protocol.MaxInFlight);
    }
}

// Public prototypes contain no executor or privilege selector.
public sealed record ClientClick(string SessionId, string SnapshotId, string ElementId, int TimeoutMs) : IBody
{
    public void Validate()
    {
        Protocol.CheckId(SessionId);
        Protocol.CheckId(SnapshotId);
        Protocol.CheckId(ElementId);
        Protocol.Require(TimeoutMs is > 0 and <= Protocol.MaxTimeoutMs);
    }
}

public sealed record PanelStatus : IBody
{
    public void Validate() { }
}

// Broker -> Manager only. Not an RPC method. A press contains no key codes or text.
public readonly record struct StopPress(long Tick,int ForegroundPid);
public sealed record StopSignal(Scope Scope,bool Ready,string? Error=null,StopPress? Press=null,
    int ForegroundPid=0,Privilege Foreground=Privilege.Unknown,string? Receipt=null);
