using CuaMux.Contracts;

namespace CuaMux.Manager;

public sealed partial class Coordinator
{
    private readonly PermissionGroups groups;

    private void CheckAssignment(Actor actor,GrantedItem[] items)
    {
        foreach(var item in items)
        {
            if(item.Session!=null) PanelBinding(item.Session);
            if(item.Key=="Runtime")
                Protocol.Require(!registry.Actors.Any(a=>a!=actor && a.Has(Rights.Runtime,Now)),"CONTROL_BUSY");
            if(item.Key=="Sessions" && cfg.Management.ExclusiveSessions)
                Protocol.Require(!registry.Conflicts(actor,item.Session,Now),"CONTROL_BUSY");
        }
    }

    private async Task SaveGroupsAsync(PanelCommand q,CancellationToken token)
    {
        Protocol.Require(!writingSettings && journal.Healthy,"BUSY");
        int generation=gui.Generation,epoch=queue.Epoch;
        writingSettings=true;
        try
        {
            // Stage JSON and flush outside the emergency-stop lock. Revalidate inside it on each replace.
            await Task.Run(()=>groups.Commit(q.Groups!,replace=>
            {
                lock(sync)
                {
                    token.ThrowIfCancellationRequested();
                    Protocol.Require(gui.Wanted && gui.Generation==generation && queue.Epoch==epoch &&
                        !queue.Stopped && !closing && journal.Healthy,"ACCESS_CHANGED");
                    Sweep();
                    CommitGroups(q,replace);
                }
            }),token);
        }
        finally {lock(sync) writingSettings=false;}
    }

    private void CommitGroups(PanelCommand q,Action replace)
    {
        var draft=q.Groups!;
        PermissionGroups.Validate(draft);
        Protocol.Require(draft.Revision==groups.Current.Revision,"GROUPS_CHANGED");
        var selected=q.Expand??[];
        Protocol.Require(selected.All(x=>registry.Actors.Any(a=>a.Id==x.Actor && a.Access.Version==x.Version &&
            a.Items.Length>0)),"ACCESS_CHANGED");
        var changes=new List<(Actor Actor,GrantedItem[] Items)>();
        foreach(var actor in registry.Actors.Where(x=>x.Items.Length>0))
        {
            var items=PermissionGroups.Reconcile(draft,actor,selected.Any(x=>x.Actor==actor.Id),Now,groups.Current);
            if(items.OrderBy(x=>x.Key).SequenceEqual(actor.Items.OrderBy(x=>x.Key))) continue;
            CheckAssignment(actor,items);
            changes.Add((actor,items));
        }
        var additions=changes.SelectMany(x=>x.Items).ToArray();
        Protocol.Require(additions.Count(x=>x.Key=="Runtime")<=1,"CONTROL_BUSY");
        if(cfg.Management.ExclusiveSessions)
        {
            var grants=additions.Where(x=>x.Key=="Sessions").Select(x=>x.Session).ToArray();
            Protocol.Require(grants.Length<=1 || !grants.Contains(null) && grants.Distinct().Count()==grants.Length,"CONTROL_BUSY");
        }
        replace();
        registry.Enabled=PermissionGroups.Available(draft);
        foreach(var a in registry.Actors.Where(a=>a.Items.Length==0 && (a.Access.Rights & ~registry.Enabled)!=0))
        {
            registry.Assign(a,a.Access.Rights & registry.Enabled,a.Access.Session,a.Access.Until);
            journal.Write(new(Now,"Assignment","Reduced",a.Id,Source:"Groups"));
        }
        if(!registry.Enabled.HasFlag(Rights.Review))
            foreach(var t in approvals.Entries.Where(t=>t.Kind==ApprovalKind.Reviewer))
                approvals.End(t,Now,Decision.Revoked);
        foreach(var change in changes)
        {
            bool automatic=change.Actor.Automatic;
            change.Actor.ReplaceItems(change.Items,change.Actor.Profile);
            change.Actor.Automatic=automatic && change.Items.Length>0;
            journal.Write(new(Now,"Assignment","Changed",change.Actor.Id,Source:"Groups"));
        }
        approvals.Signal();
        Sweep();
    }

    private (PanelGuide Info,Actor Owner,int Version,long Expires)? guide;
    private PanelGuide? CurrentGuide()=>guide is {} g && g.Owner.Access.Version==g.Version &&
        g.Expires>Now && !queue.Stopped && g.Owner.HasItem("Assist",Now) ? g.Info : null;

    private Packet Guide(Actor actor,ClientCommand q)
    {
        Protocol.Require(actor.HasItem("Assist",Now),"ASSIST_DENIED");
        string page=q.Target??"settings";
        Protocol.Require(page is "sessions" or "permissions" or "settings" or "runtime","UNKNOWN_PAGE");
        if(q.Setting!=null)
            Protocol.Require(page=="settings" && Configuration().Fields.Any(x=>x.Key==q.Setting),"UNKNOWN_SETTING");
        var info=new PanelGuide(Protocol.NewId(),page,q.Setting);
        guide=(info,actor,actor.Access.Version,Now+15000);
        gui.RequestMode(GuiMode.Window,true,page,manual:true);
        return Packet.Ok(new {guide=info.Id,page,setting=q.Setting,requested=true});
    }

    private async Task<Packet> DelegatedSettings(Actor actor,ClientCommand q,CancellationToken token)
    {
        bool assisted=q.Action==CommandKind.Assist;
        if(assisted) Protocol.Require(actor.HasItem("Assist",Now),"ASSIST_DENIED");
        var action=q.Target??"read";
        var fields=Configuration().Fields;
        if(action=="read" && q.Changes==null)
        {
            var visible=fields.Where(f=>SettingsPolicy.CanRead(f.Key) && (q.Setting==null || q.Setting==f.Key) &&
                actor.HasItem("read."+f.Key,Now)).ToArray();
            var permitted=actor.Items.Where(x=>x.Until>Now && x.Key.Contains('.')).Select(x=>x.Key).ToArray();
            Protocol.Require(q.Setting==null?permitted.Length!=0:visible.Length==1,"SETTING_DENIED");
            return Packet.Ok(new {version=settingsVersion,fields=visible,permitted});
        }

        Protocol.Require(action is "apply" or "save" && q.Changes!=null && q.Setting==null,"INVALID_SETTINGS");
        Protocol.Require(!writingSettings && journal.Healthy,"BUSY");
        Protocol.Require(q.Version==settingsVersion,"CONFIG_CHANGED");
        var edits=q.Changes!;
        int version=actor.Access.Version,epoch=queue.Epoch;
        bool Allowed()=>actor.Access.Version==version && !closing && queue.Epoch==epoch &&
            (!assisted || actor.HasItem("Assist",Now)) && edits.All(e=>SettingsPolicy.CanWrite(e.Key,action=="apply") &&
                    actor.HasItem(action+"."+e.Key,Now));
        Protocol.Require(Allowed(),"SETTING_DENIED");
        if(action=="apply")
            await ApplyRuntimeAsync(SettingsPolicy.Patch(Effective,edits,true),Allowed,token);
        else
        {
            var store=settingsStore??throw new ProtocolException("NO_CONFIG");
            var previous=savedSettings;
            var next=SettingsPolicy.Patch(previous,edits,false);
            writingSettings=true;
            await PersistAsync(store,previous,next,token,Allowed);
        }
        lock(sync)
        {
            foreach(var edit in edits) journal.Write(new(Now,"Setting",action,actor.Id,Source:edit.Key));
            return Packet.Ok(new {version=settingsVersion,changed=edits.Select(x=>x.Key),action});
        }
    }
}
