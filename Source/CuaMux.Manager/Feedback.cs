namespace CuaMux.Manager;

public enum SoundCue { Notification, EmergencyStop, Resume, Warning }

public sealed partial class Coordinator
{
    // The host only posts to a nonblocking mailbox. Never play audio or call the shell under sync.
    internal Action<SoundCue,bool>? PostSound { get; init; }
    internal Action<SoundCue>? PreviewSound { get; init; }
    private bool StopFault=>listenerLost || stopError!=null || listeners?.Failed==true;

    private void Cue(SoundCue cue)
    {
        var options=cfg.Sounds;
        if(closing || !options.Enabled) return;
        bool enabled=cue switch
        {
            SoundCue.Notification=>cfg.ApprovalNotification.Sound,
            SoundCue.EmergencyStop=>options.EmergencyStop,
            SoundCue.Resume=>options.Resume,
            SoundCue.Warning=>options.Warning,
            _=>false
        };
        if(enabled) PostSound?.Invoke(cue,options.RespectQuiet);
    }

    // A hidden panel sleeps between signals. Session expiry, job completion and a broker
    // timeout can all happen without a client request. Reuse the existing maintenance tick.
    private readonly record struct Indicators(bool Executor,bool Broker,bool Elevated,int Sessions,
        bool Busy,bool Locked,bool Audit,bool CheckTarget,bool StopFault)
    {
        public bool Warning=>!Audit || CheckTarget || StopFault;
    }
    private Indicators? previous;
    private void ObserveTray()
    {
        var current=new Indicators(worker.Generation!=null,Online,Online && elevatedReady,registry.Count,
            queue.Active>0,queue.Locked,journal.Healthy,execution.Uncertain,StopFault);
        if(previous==current) return;
        if(current.Warning && previous is not {Warning:true}) Cue(SoundCue.Warning);
        previous=current;
        if(gui.Wanted) gui.Signal();
    }
}
