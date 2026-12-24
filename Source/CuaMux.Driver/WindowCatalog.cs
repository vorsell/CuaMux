using System.Text.Json.Nodes;
using CuaMux.Contracts;
using CuaMux.Platform;

namespace CuaMux.Driver;

internal sealed class WindowCatalog(IDriver driver, IWindowSystem system, IDesktopState desktop, bool elevated)
{
    private Dictionary<string,Target> entries = [];
    public async Task<CatalogEntry[]> ListAsync(CancellationToken token)
    {
        var raw=await driver.InvokeAsync("list_windows",new { on_screen_only=false },token);
        var rows=raw["structuredContent"]?["windows"] as JsonArray ?? throw new DriverError(Failure.InvalidReply);
        var previous=entries.Values.ToDictionary(x=>x.Key);
        var updated=new Dictionary<string,Target>();
        var seen=new HashSet<long>();
        foreach(var w in rows)
        {
            token.ThrowIfCancellationRequested();
            if(!int.TryParse(w?["pid"]?.ToString(),out var pid) || pid<=0 ||
                !long.TryParse(w?["window_id"]?.ToString(),out var id) || id<=0 || !seen.Add(id)) continue;
            var target=system.Inspect(id,pid,w?["app_name"]?.ToString()??"",Protocol.NewId());
            if(target==null) { system.Forget(id); continue; }
            if(previous.TryGetValue(target.Key,out var existing))
                target=target with { Info=target.Info with { Id=existing.Info.Id } };
            updated[target.Info.Id]=target;
        }
        foreach(var t in previous.Values.Where(t=>!seen.Contains(t.Key.DriverId))) system.Forget(t.Key.DriverId);
        entries=updated;
        return entries.Values.Select(t=>new CatalogEntry(t.Info, t.Key.Match)).ToArray();
    }

    internal Target? Current(string id)
    {
        if(!entries.TryGetValue(id,out var t)) return null;
        var key=t.Key;
        var target=system.Inspect(key.DriverId,key.Pid,t.Info.App,id);
        return key==target?.Key ? target : null;
    }
    internal Target Check(string id)
    {
        var current=Current(id) ?? throw new DriverError(Failure.TargetChanged);
        if (current.Info.Privilege==Privilege.Unknown || !elevated && current.Info.Privilege!=Privilege.Standard || current.Key.Match==null)
            throw new DriverError(Failure.PermissionRequired);
        if (!desktop.InputAccessible()) throw new DriverError(Failure.DesktopLocked);
        return current;
    }
}
