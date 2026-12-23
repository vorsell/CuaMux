using CuaMux.Contracts;

namespace CuaMux.Manager;

internal enum Disposition { None, Standby, Exit }

internal sealed class Lifecycle(long now)
{
    public ShutdownRequest? Preparing {get;set;}
    public bool Pinned { get; set; }
    public bool Panel { get; set; }
    public long? ShutdownAt { get; private set; }
    public bool WhenNoSessions { get; private set; }
    public int? IdlePlan { get; private set; }
    private long idleSince=now,workerSince=now,planSince=now;
    private bool busy;
    public long? IdleDeadline=>IdlePlan is int delay && !busy ? planSince+delay*1000L : null;

    public void Activity(long time)=>idleSince=workerSince=planSince=time;
    public void Plan(ClientCommand q,long time)
    {
        long? at=q.At?.ToUnixTimeMilliseconds();
        if(q.AfterSeconds.HasValue) at=time+q.AfterSeconds.Value*1000L;
        Protocol.Require(at==null || at>time,"INVALID_TIME");
        Preparing=null;
        ShutdownAt=at;
        IdlePlan=q.IdleSeconds;
        WhenNoSessions=q.WhenNoSessions==true;
        planSince=time;
    }

    public Disposition Evaluate(long time,Settings options,bool working,bool waiting,
        bool bound,bool stopped,bool ready,bool openingPanel=false)
    {
        // An explicit plan is independent of normal idle reclamation. Service retirement
        // is housekeeping, not user activity, and must not restart the shutdown countdown.
        if(Preparing!=null)
        {
            if(working || busy) planSince=time;
            busy=working;
            return Disposition.None;
        }
        if(ShutdownAt<=time || WhenNoSessions && IdlePlan==null && !working && !bound && !waiting && !stopped) return Disposition.Exit;
        bool occupied=working || waiting || WhenNoSessions && (bound || stopped);
        if(occupied || busy) Activity(time);
        busy=occupied;
        if(IdleDeadline<=time) return Disposition.Exit;
        if(working || bound || stopped) return Disposition.None;

        bool keep=options.IdleAction switch
        {
            IdleMode.Exit=>false,
            IdleMode.Auto=>Pinned || Panel || openingPanel,
            _=>true
        };
        if(!keep && !waiting && ShutdownAt==null && IdlePlan==null && time-idleSince>=options.IdleSeconds*1000L)
            return Disposition.Exit;
        if(ready && options.IdleAction!=IdleMode.KeepAlive && options.ExecutorIdleSeconds>0 && time-workerSince>=options.ExecutorIdleSeconds*1000L)
            return Disposition.Standby;
        return Disposition.None;
    }
}
