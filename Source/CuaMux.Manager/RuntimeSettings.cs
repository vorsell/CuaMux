using CuaMux.Platform;
using CuaMux.Contracts;

namespace CuaMux.Manager;

public sealed partial class Coordinator
{
    private readonly SettingsStore? settingsStore;
    private Settings savedSettings;
    private PanelSettings? settingsView;
    private int settingsVersion=1;
    private bool writingSettings,switchingHotkey,listenerLost;
    private Settings Effective=>cfg with {Gui=cfg.Gui with {Language=gui.Language,Theme=gui.Theme}};
    internal string? ScreenshotFolder { get {lock(sync) return settingsStore?.Screenshots(cfg);} }

    private PanelSettings Configuration()=>settingsView??=new(settingsVersion,
        SettingsPolicy.Describe(savedSettings,Effective),settingsStore?.Logs(cfg)??"",settingsStore?.Screenshots(cfg)??"");

    private void SettingsChanged()
    {
        settingsVersion++;
        settingsView=null;
        gui.Signal();
    }

    // Invoked under sync on the private panel connection. Validate the entire candidate
    // before applying any fields. Disk I/O must not block the emergency stop lock.
    private Task? Configure(PanelCommand q,CancellationToken token)
    {
        Protocol.Require(!writingSettings,"BUSY");
        if(q.Action!=PanelAction.RefreshSettings)
            Protocol.Require(q.Version==settingsVersion,"CONFIG_CHANGED");
        if(q.Action==PanelAction.ApplySettings)
        {
            int generation=gui.Generation;
            return ApplyRuntimeAsync(SettingsPolicy.Patch(Effective,q.Changes!,true),
                ()=>gui.Generation==generation && gui.Wanted,token);
        }
        var store=settingsStore??throw new ProtocolException("NO_CONFIG");
        var previous=savedSettings;
        Settings? write=q.Action==PanelAction.SaveSettings?SettingsPolicy.Patch(previous,q.Changes!,false):null;
        writingSettings=true;
        int savingGeneration=gui.Generation,epoch=queue.Epoch;
        return PersistAsync(store,previous,write,token,()=>gui.Wanted && gui.Generation==savingGeneration &&
            queue.Epoch==epoch && !queue.Stopped && !closing && settingsVersion==q.Version);
    }

    private async Task PersistAsync(SettingsStore store,Settings previous,Settings? write,CancellationToken token,Func<bool>? valid=null)
    {
        try
        {
            var result=await Task.Run(()=>
            {
                if(write==null) return store.Load();
                if(valid==null) store.Save(previous,write);
                else store.Save(previous,write,replace=>
                {
                    lock(sync)
                    {
                        token.ThrowIfCancellationRequested();
                        Protocol.Require(valid(),"ACCESS_CHANGED");
                        replace();
                    }
                });
                return write;
            },token);
            lock(sync)
            {
                savedSettings=result;
                SettingsChanged();
            }
        }
        catch(ProtocolException) {throw;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {throw new ProtocolException("CONFIG_IO");}
        finally {lock(sync) writingSettings=false;}
    }

    private async Task<Packet> ReloadAsync(Actor actor,CancellationToken token)
    {
        Require(actor,Rights.Runtime);
        Protocol.Require(!writingSettings,"BUSY");
        var saved=reload?.Invoke()??throw new ProtocolException("NO_CONFIG");
        saved.Validate();
        // Compare with live values, including a prior Save that has not yet been applied.
        // A reload must never give a caller write access to a user-only field.
        var diff=SettingsPolicy.Describe(saved,Effective).Where(f=>f.Saved!=f.Current).ToArray();
        bool restart=diff.Any(f=>f.Effect==SettingEffect.Restart);
        var changed=diff.Where(f=>f.Effect!=SettingEffect.Restart).ToArray();
        bool Authorized()=>changed.All(f=>SettingsPolicy.CanWrite(f.Key,true) &&
            (actor.Items.Length==0 || actor.HasItem("apply."+f.Key,Now)));
        Protocol.Require(Authorized(),"SETTING_DENIED");
        var version=actor.Access.Version;
        var effective=changed.Length==0?Effective:
            SettingsPolicy.Patch(Effective,changed.Select(f=>new SettingEdit(f.Key,f.Saved)),true);
        await ApplyRuntimeAsync(effective,()=>actor.Has(Rights.Runtime,Now) && actor.Access.Version==version && Authorized(),
            token,saved);
        return Packet.Ok(new {restartRequired=restart});
    }

    // Called under sync. Reserve the dispatch boundary, but never hold sync while
    // waiting for physical keys, joining the hook thread or contacting the broker.
    private async Task ApplyRuntimeAsync(Settings next,Func<bool> valid,CancellationToken token,Settings? saved=null)
    {
        var before=cfg.EmergencyStop;
        var after=next.EmergencyStop;
        if(listeners==null || before==after)
        {
            if(saved!=null) savedSettings=saved;
            SetRuntime(next);
            return;
        }
        Protocol.Require(queue.Active==0 && launch==null && !brokerClosing && !queue.Locked,"BUSY");
        int version=settingsVersion,epoch=queue.Epoch;
        writingSettings=switchingHotkey=true;
        gui.Signal();
        Task Change(EmergencyStopSettings settings)=>broker is IBrokerStopControl link?
            link.ChangeStopAsync(settings):listeners.ChangeAsync(settings);
        try
        {
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            await Change(after);
            lock(sync)
            {
                if(!closing && !queue.Stopped && !queue.Locked && epoch==queue.Epoch &&
                    settingsVersion==version && valid() && !token.IsCancellationRequested)
                {
                    if(saved!=null) savedSettings=saved;
                    listenerLost=false;
                    SetRuntime(next);
                    return;
                }
            }
            try { await Change(before); }
            catch(Exception) {throw new ProtocolException("LISTENER_LOST");}
            token.ThrowIfCancellationRequested();
            throw new ProtocolException("CONFIG_CHANGED");
        }
        catch(ProtocolException ex) when(ex.Message=="LISTENER_LOST")
        {
            lock(sync)
            {
                listenerLost=true;
                if(!closing && broker is IBrokerStopControl && !Online) BeginClose();
                if(!closing && !queue.Stopped)
                {
                    StopLocked("listener",null);
                    int fence=lastStop;
                    _=Task.Run(()=>FinishLocalAsync(fence,true));
                }
            }
            throw;
        }
        finally
        {
            lock(sync)
            {
                writingSettings=switchingHotkey=false;
                gui.Signal();
                Pump();
            }
        }
    }

    // Reload and panel Apply share one policy. In particular, changes may narrow or
    // revoke an existing grant but never extend it or silently start an elevated worker.
    private void SetRuntime(Settings next)
    {
        if(!next.Elevation.Enabled && cfg.Elevation.Enabled) BeginClose();
        if(Online && next.Elevation.BrokerSeconds>0)
            brokerUntil=Math.Min(brokerUntil??long.MaxValue,Now+next.Elevation.BrokerSeconds*1000L);
        foreach(var t in approvals.Entries.Where(t=>t.Kind==ApprovalKind.Elevation &&
            (t.Waiting || t.State==Decision.Active)))
            if(!t.Abilities.All(next.Elevation.Grant.AllowedAbilities.Contains) ||
                t.Seconds>next.Elevation.Grant.MaxSeconds || t.Operations>next.Elevation.Grant.MaxOperations)
                approvals.End(t,Now,Decision.Revoked);
        cfg=next;
        gui.Language=cfg.Gui.Language;
        gui.Theme=cfg.Gui.Theme;
        SettingsChanged();
        Sweep();
    }
}
