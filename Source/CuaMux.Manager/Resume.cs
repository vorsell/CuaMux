using CuaMux.Contracts;

namespace CuaMux.Manager;

public sealed partial class Coordinator
{
    private (Caller Caller,ClientReady Ready) OpenCaller(ClientOpen open)
    {
        open.Validate();
        var mode=cfg.Identity.ResumeMode;
        if(open.ResumeKind!=null)
        {
            Sweep();
            Protocol.Require(open.ResumeKind=="manual" || open.ResumeKind=="automatic" && mode==ResumeMode.Automatic ||
                open.ResumeKind=="shared" && mode==ResumeMode.Shared,"RESUME_DISABLED");
        }
        if(open.ResumeKind=="shared")
        {
            // Sharing creates an independent ordinary binding, never a credential for the owner.
            var source=registry.Sessions.SingleOrDefault(b=>b.Caller.Actor.Owner==open.Owner &&
                b.Caller.Context==open.Context && b.Id==open.ResumeSession);
            if(source==null || !registry.Live(source,Now) || source.Generation!=worker.Generation ||
                source.Elevated || source.Grant!=null || source.AuthorizationVersion!=0 ||
                source.Details?.Privilege is Privilege.Elevated or Privilege.Unknown)
                throw new ProtocolException("SESSION_EXPIRED");
            var fresh=registry.Open(open,Now);
            fresh.Caller.Actor.BlockAuto=true;
            var copy=registry.Acquire(fresh.Caller,source.Window,source.Generation,Now,source.Ttl);
            copy.Match=source.Match;
            copy.Details=source.Details;
            journal.Write(new(Now,"Resume","Shared",fresh.Caller.Id,copy.Id));
            return fresh;
        }
        var pair=registry.Open(open,Now);
        if(open.InspectOnly) return pair;
        var actor=pair.Caller.Actor;
        if(open.ResumeSession!=null)
        {
            var original=registry.Require(pair.Caller,open.ResumeSession,Now);
            Protocol.Require(original.Generation==worker.Generation,"STALE_TARGET");
            Protocol.Require(!writingSettings && waking==0 && !registry.Sessions.Any(b=>b.Caller.Actor==actor && queue.HasWork(b)),"BUSY");
            if(cfg.Identity.RevokePrivilegedOnResume)
            {
                registry.Assign(actor,Rights.None,null,0);
                foreach(var t in approvals.Entries.Where(t=>t.Owner.Actor==actor))
                    approvals.End(t,Now,Decision.Revoked);
                Sweep();
            }
            pair=registry.Rotate(pair.Caller);
            journal.Write(new(Now,"Resume",cfg.Identity.RevokePrivilegedOnResume?"Revoked":"Revalidated",
                actor.Id,original.Id,Source:open.ResumeKind));
            gui.Signal();
        }
        var bindings=registry.Sessions.Where(b=>b.Caller.Actor==actor && registry.Live(b,Now))
            .ToDictionary(b=>b.Caller.Context,b=>b.Id);
        return (pair.Caller,pair.Ready with {ResumeMode=mode.ToString().ToLowerInvariant(),Bindings=bindings});
    }
}
