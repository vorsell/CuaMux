using CuaMux.Contracts;

namespace CuaMux.Manager;

public sealed partial class Coordinator
{
    private sealed record GroupInput(string Id,Assignment Access,string? Profile,GrantedItem[] Items);

    // Snapshot under the coordinator lock, calculate on immutable inputs outside it.
    // SaveGroups still recomputes the result with current versions, scopes and deadlines.
    private static GroupImpact[] PreviewGroups(GroupDocument draft,GroupDocument baseline,
        GroupInput[] actors,long now,CancellationToken token)
    {
        PermissionGroups.Validate(draft);
        Protocol.Require(draft.Revision==baseline.Revision && draft.CatalogVersion==baseline.CatalogVersion &&
            (draft.Archived??[]).SequenceEqual(baseline.Archived??[]),"GROUPS_CHANGED");
        var enabled=PermissionGroups.Available(draft);
        var changes=new List<GroupImpact>();
        foreach(var a in actors)
        {
            token.ThrowIfCancellationRequested();
            if(a.Items.Length==0)
            {
                var lost=Enum.GetValues<Rights>().Where(r=>r!=Rights.None && a.Access.Rights.HasFlag(r) &&
                    !enabled.HasFlag(r)).Select(r=>new GrantedItem(r.ToString(),"",a.Access.Session,a.Access.Until)).ToArray();
                if(lost.Length!=0) changes.Add(new(a.Id,a.Access.Version,lost,[],[]));
                continue;
            }
            var live=a.Items.Where(i=>i.Until>now).ToArray();
            var keep=GrantedItem.Project(draft,live,a.Profile,false,baseline);
            var expanded=GrantedItem.Project(draft,live,a.Profile,true,baseline);
            var row=new GroupImpact(a.Id,a.Access.Version,live.Except(keep).ToArray(),
                keep.Except(live).ToArray(),expanded.Except(keep).ToArray());
            if(row.Lost.Length+row.Changed.Length+row.Optional.Length>0) changes.Add(row);
        }
        var result=changes.ToArray();
        // Leave room for the longest legal request ID. Refuse a partial preview.
        Wire.Encode(Wire.Success(new string('x',64),new PanelReceipt("OK",result)));
        return result;
    }
}
