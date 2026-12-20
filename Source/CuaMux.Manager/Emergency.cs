using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.Manager;

// Cumulative counts refer to steps. "Submitted" is a manager handoff, not proof that the
// OS delivered input. A late receipt can update accounting, never the job's authority.
internal sealed class ExecutionCounts
{
    private long completed,cancelled,failed,unknown,releaseUnconfirmed,submitted;
    private long? lastDispatchTick,lastReceiptTick;
    public bool Uncertain=>unknown>0 || releaseUnconfirmed>0;
    public void Sent(Job job)
    {
        job.Submitted++;
        submitted++;
        lastDispatchTick=Environment.TickCount64;
    }
    public void Record(StepResult result)
    {
        lastReceiptTick=Environment.TickCount64;
        if(result.Cleanup==Cleanup.Unconfirmed) releaseUnconfirmed++;
        switch(result.Status)
        {
            case StepStatus.Completed: completed++; break;
            case StepStatus.Cancelled: cancelled++; break;
            case StepStatus.Unknown: unknown++; break;
            default: failed++; break;
        }
    }
    public void Finish(Job job,int receipts)
    {
        cancelled+=job.Steps.Length-job.Submitted;
        unknown+=job.Submitted-receipts;
        for(int i=receipts;i<job.Submitted;i++)
            if(job.Steps[i].Writes) releaseUnconfirmed++;
    }
    public object Describe()=>new { submitted,completed,cancelled,failed,unknown,releaseUnconfirmed,
        lastDispatchTick,lastReceiptTick,checkTarget=Uncertain };
}

public sealed partial class Coordinator
{
    private readonly StopListeners? listeners;
    internal Support HotkeySupport=>listeners==null ? Support.Unsupported:Support.Supported;
    private readonly ExecutionCounts execution=new();
    private string? origin,stopError;
    private bool userResume,resuming;
    private int lastStop;
    private long blockedTick,blockedAt;
    private long? confirmedTick;
    private StopPress? capture;

    private object StopStatus()=>new { origin,lastStop,stopConfirmed,userResume,stopError,capture,
        blockedTick,confirmedTick,policy=cfg.StopPolicy,cleaning=queue.Active>0 || brokerClosing || launch!=null };

    private void RequireStop(Actor actor,bool resume)
    {
        bool delegated=resume ? cfg.Management.SessionResume:cfg.Management.SessionStop;
        Protocol.Require(actor.Has(resume?Rights.Resume:Rights.Stop,Now) ||
            delegated && actor.Has(Rights.Sessions,Now,actor.Access.Session),"CONTROL_REQUIRED");
    }

    private void StopLocked(string source,StopPress? press,string? actor=null)
    {
        bool first=!queue.Stopped;
        queue.Boundary(true,queue.Locked);
        lastStop=queue.Epoch;
        gui.Signal();
        blockedTick=Environment.TickCount64;
        blockedAt=Now;
        confirmedTick=null;
        stopError=null;
        stopConfirmed=false;
        bool human=source!="client";
        if(!userResume || human) { origin=source; capture=press; }
        userResume|=human;
        if(first) Cue(SoundCue.EmergencyStop);
        SweepJobs();
        CancelLaunch();
        approvals.Invalidate(Now,retain:cfg.StopPolicy==StopPolicy.Retain);
        approvals.Signal();
        if(cfg.StopPolicy==StopPolicy.ShutdownBroker) BeginClose();
        foreach(var b in registry.Sessions)
        {
            trees.Forget(b);
            b.Accessibility=null;
            b.Frame=null;
            b.Snapshot=null;
            b.Tree=null;
        }
        summaries.Clear();
        probes.Clear();
        cache.Clear();
        journal.Write(new(Now,"Emergency","Fenced",actor,Step:lastStop,Source:source));
        Sweep();
    }

    private void OnPress(string source,StopPress press)
    {
        int epoch;
        lock(sync)
        {
            if(closing) return;
            StopLocked(source,press);
            epoch=lastStop;
        }
        _=FinishLocalAsync(epoch,true);
    }

    private async Task FinishLocalAsync(int epoch,bool halt)
    {
        try { await TransitionAsync(epoch,halt); }
        catch(Exception) { /* A failed acknowledgement leaves the stop latched and visible in status. */ }
        finally { if(!halt) lock(sync) resuming=false; }
    }

    internal Task<Packet> PanelEmergencyAsync(int? resumeEpoch=null)
    {
        int epoch;
        lock(sync)
        {
            Protocol.Require(life.Panel && !closing,"PANEL_REQUIRED");
            if(resumeEpoch==null) StopLocked("panel",null);
            else Protocol.Require(queue.Stopped && resumeEpoch==queue.Epoch && stopConfirmed,"STALE_STOP");
            epoch=queue.Epoch;
        }
        return TransitionAsync(epoch,resumeEpoch==null);
    }

    private void TryAutoResume()
    {
        if(switchingHotkey || listenerLost || cfg.EmergencyStop.RequireManualResume || !queue.Stopped || !stopConfirmed || queue.Locked ||
           resuming || queue.Busy || brokerClosing || launch!=null || waking!=0 || execution.Uncertain ||
           Now-blockedAt<1000 || stopError!=null) return;
        resuming=true;
        int epoch=queue.Epoch;
        _=Task.Run(()=>FinishLocalAsync(epoch,false));
    }

    private async Task<Packet> TransitionAsync(int epoch,bool halt)
    {
        await transitions.WaitAsync();
        try
        {
            bool useBroker;
            lock(sync)
            {
                Protocol.Require(!closing && queue.Stopped && (halt?lastStop:queue.Epoch)==epoch,"STALE_STOP");
                if(!halt) Protocol.Require(stopConfirmed && !queue.Locked,"STALE_STOP");
                useBroker=broker?.Generation!=null && !brokerClosing;
            }
            await Task.WhenAll(worker.HaltAsync(!halt),useBroker?broker!.HaltAsync(!halt):Task.CompletedTask);
            lock(sync)
            {
                Protocol.Require(!closing && queue.Stopped && (halt?lastStop:queue.Epoch)==epoch,"STALE_STOP");
                if(halt)
                {
                    stopConfirmed=true;
                    confirmedTick=Environment.TickCount64;
                }
                else
                {
                    queue.Resume(epoch);
                    stopError=null;
                    Cue(SoundCue.Resume);
                    userResume=false;
                    stopConfirmed=false;
                }
                gui.Signal();
                journal.Write(new(Now,"Emergency",halt?"Acknowledged":"Resumed",Step:epoch,Source:origin));
                return Packet.Ok(new { stopped=queue.Stopped,epoch });
            }
        }
        catch(Exception)
        {
            lock(sync)
            {
                if(lastStop==epoch && queue.Stopped)
                {
                    stopError=halt?"STOP_UNCONFIRMED":"RESUME_UNCONFIRMED";
                    gui.Signal();
                    journal.Write(new(Now,"Emergency",stopError,Step:epoch,Source:origin));
                }
            }
            throw;
        }
        finally { transitions.Release(); }
    }
}
