#requires -Version 7.2
# Live, read-only test. Use an offline Manager and a unique, dedicated test window.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Title)
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSScriptRoot '../scripts/cu.psm1') -Force
$owner='tree-'+[guid]::NewGuid().ToString('N')
if((cu status -Json | ConvertFrom-Json).running -ne $false){throw 'MANAGER_ALREADY_RUNNING'}
$first=cu acquire -Title $Title -Owner $owner -NoProbe
try{
    if($first.accessibility.source -ne 'skipped'){throw 'UNEXPECTED_PROBE'}
    $other=cu acquire -Title $Title -Owner "$owner-2" -ForceProbe
    try{
        if($other.accessibility.source -ne 'probe'){throw 'FORCE_NOT_RUN'}
        $cached=(cu target -Title $Title -Owner $owner -NoProbe).accessibility
        if($cached.source -ne 'cache'){throw 'NO_REUSE'}
        $probe=(cu info -ForceProbe -Owner $owner).accessibility
        $tree=cu tree -Owner $owner -MaxChildren 3
        if(!$tree.nodes.Count){throw 'EMPTY_TEST_WINDOW'}
        $id=$tree.snapshotId
        $reused=(cu target -Title $Title -Owner "$owner-2").accessibility
        if(!$reused.cached -or $reused.invalidatedActionableSnapshots -ne 0 -or !(cu snapshot -Owner $owner).snapshots[0].actionable){throw 'IMPLICIT_REVOCATION'}
        $forced=(cu target -Title $Title -Owner "$owner-2" -ForceProbe).accessibility
        if($forced.source -ne 'probe' -or $forced.invalidatedActionableSnapshots -ne 1 -or (cu snapshot -Owner $owner).snapshots[0].actionable){throw 'REVOCATION_COUNT'}
        $item=$tree.nodes[0]
        if(!($tree | Out-String -Width 200).Contains("[$($item.id)]")){throw 'MISSING_CONSOLE_VIEW'}
        $detail=cu element -Id $item.id -Snapshot $id -Path -Text -Count 3 -Owner $owner
        if($detail.element.id -ne $item.id -or $detail.element.path[-1] -ne $item.id){throw 'WRONG_ELEMENT'}
        $found=cu find -Snapshot $id -Role $item.role -Count 1 -Path -Owner $owner -Json | ConvertFrom-Json
        if(!$found.matches -or $found.nodes[0].role -ne $item.role){throw 'SEARCH_FAILED'}
        if($found.matches -gt 1){
            $page=cu find -Snapshot $id -Role $item.role -Offset $found.nextOffset -Count 1 -Owner $owner
            if($page.nodes[0].id -eq $found.nodes[0].id){throw 'REPEATED_PAGE'}
        }
        try{ $null=cu tree -Snapshot $id -Owner "$owner-2";throw 'SNAPSHOT_LEAK' }
        catch{if($_ -notmatch 'STALE_SNAPSHOT'){throw}}
        $fresh=cu tree -Refresh -Owner $owner
        if($fresh.snapshotId -eq $id){throw 'REFRESH_FAILED'}
        $regex=cu find -Snapshot $id -Regex -Name '.+' -Count 1 -Owner $owner
        if(!$regex.matches){throw 'REGEX_FAILED'}
        $diff=cu diff -From $id -Snapshot $fresh.snapshotId -Summary -Owner $owner
        if($diff.fromSnapshotId -ne $id -or !$diff.summary){throw 'DIFF_FAILED'}
        $cache=cu snapshot -Owner $owner
        if($cache.snapshots.Count -ne 2){throw 'SNAPSHOT_COUNT'}
        $null=cu snapshot -Drop $fresh.snapshotId -Owner $owner
        if((cu tree -Snapshot $id -Owner $owner).snapshotId -ne $id){throw 'HISTORY_LOST'}
        $null=cu target -Title $Title -Owner $owner
        try{ $null=cu element -Id $item.id -Owner $owner;throw 'REBIND_LEAK' }
        catch{if($_ -notmatch 'STALE_SNAPSHOT'){throw}}
        [pscustomobject]@{Probe=$probe.status;Captured=$tree.captured;SharedCapability=$reused.cached;ForcedRevocations=$forced.invalidatedActionableSnapshots;Matches=$found.matches;Isolated=$true}
    }finally{ $null=cu release -Session $other.session -Owner "$owner-2" }
}finally{
    $null=cu release -Session $first.session -Owner $owner
    $state=cu status
    if($state.instance -eq $first.instance -and !$state.pinned -and !$state.leases){cu stop -Owner $owner -Json}
}
