using CuaMux.Contracts;

namespace CuaMux.Panel;

internal enum TrayStatus { Standby, Idle, Active, Paused, Stopped }
internal enum TrayBadge { None, Broker, Pending, Warning }

internal readonly record struct TrayVisual(TrayStatus Status,TrayBadge Badge,string Tip)
{
    public static TrayVisual From(PanelView view,Func<string,string> tr)
    {
        var r=view.Runtime;
        var status=r.Stopped ? TrayStatus.Stopped : r.Paused ? TrayStatus.Paused :
            view.Sessions.Length!=0 || r.Active>0 ? TrayStatus.Active :
            r.Executor || r.ElevatedExecutor ? TrayStatus.Idle : TrayStatus.Standby;
        int pending=view.Tickets.Count(t=>t.State=="Pending" && t.Mode!="TwoStep");
        bool warning=!r.Audit || r.CheckTarget || r.StopFault;
        var badge=warning ? TrayBadge.Warning : pending>0 ? TrayBadge.Pending :
            r.Broker ? TrayBadge.Broker : TrayBadge.None;
        // Preserve lower-priority indicators in the tooltip, even when their badge is obscured.
        var details=new List<string>{"CuaMux",tr(status switch
        {
            TrayStatus.Standby=>"standby", TrayStatus.Idle=>"trayIdle", TrayStatus.Active=>"trayActive",
            TrayStatus.Paused=>"paused", _=>"stopped"
        })};
        if(warning) details.Add(tr("trayWarning"));
        if(pending>0) details.Add(string.Format(tr("pendingTip"),pending));
        if(r.Broker) details.Add(tr("broker"));
        if(r.Locked) details.Add(tr("locked"));
        return new(status,badge,string.Join(" · ",details));
    }

    public static Icon Load(TrayStatus status,TrayBadge badge,int pixels)
    {
        string name="Icons."+status+(badge==TrayBadge.None?"":badge.ToString())+".ico";
        using var stream=typeof(TrayVisual).Assembly.GetManifestResourceStream(name)
            ??throw new InvalidOperationException("MISSING_TRAY_ICON");
        return new Icon(stream,pixels,pixels);
    }
}
