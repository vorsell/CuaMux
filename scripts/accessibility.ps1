# Use structured results for callers. Only the default console view is compact.
function Add-TreeParameters($request,$bound){
    $keys=@('Snapshot','Refresh','Offset')
    switch($request.action){
        {$_ -in 'acquire','target'} {$keys=@('NoProbe','ForceProbe','ProbeMode','ProbeTimeoutMs')}
        'info' {$keys=@('ForceProbe','ProbeTimeoutMs')}
        'run' {$keys=@('Summary')}
        'click' {$keys=@('Snapshot','Id')}
        'set' {$keys=@('Snapshot','Id','Value')}
        'scroll-into-view' {$keys=@('Snapshot','Id')}
        'tree' {$keys+=@('Node','Depth','MaxChildren','MaxNodes','Raw')}
        'snapshot' {$keys=@('Drop','Clear')}
        'diff' {$keys=@('From','Snapshot','Summary','Node','Bounds','Path','Offset')}
        'find' {$keys+=@('Regex','CaseSensitive','Node','Name','Value','Role','State','Exact','Interactive','Path','MaxNodes')}
        'element' {$keys=@('Snapshot','Offset','Id','Path','Field')}
        default {$keys=@()}
    }
    if($request.action -eq 'snapshot' -and $bound.ContainsKey('Count')){throw 'BAD_SNAPSHOT_OPTIONS'}
    if($request.action -in 'tree','find','element'){$keys+='Bounds'}
    foreach($key in 'Regex','CaseSensitive','From','Summary','Drop','Clear','Bounds','ForceProbe','NoProbe','ProbeMode','ProbeTimeoutMs','Snapshot','Refresh','Node','Depth','MaxChildren','MaxNodes','Offset','Raw','Id','Name','Value','Role','State','Exact','Interactive','Path','Field'){
        if($bound.ContainsKey($key) -and $key -notin $keys){throw 'BAD_TREE_ACTION'}
    }
    foreach($key in $keys){
        if(!$bound.ContainsKey($key)){continue}
        $name=if($key -eq 'Snapshot'){'snapshotId'}else{$key.Substring(0,1).ToLowerInvariant()+$key.Substring(1)}
        $v=$bound[$key]
        if($key -eq 'ProbeMode'){$v=$v.ToLowerInvariant()}
        if($v -is [switch]){$v=$v.IsPresent}
        $request[$name]=$v
    }
    if($request.action -eq 'set' -or ($request.action -eq 'click' -and ($bound.ContainsKey('Id') -or $bound.ContainsKey('Snapshot')))){
        if(!$request['snapshotId']){throw 'SNAPSHOT_REQUIRED'}
        if(!$request['id']){throw 'ELEMENT_REQUIRED'}
        if($request.action -eq 'set' -and !$bound.ContainsKey('Value')){throw 'VALUE_REQUIRED'}
        foreach($arg in 'A','B','C','D','Text','Keys','Ctrl','Alt','Shift','Count','Button','Space','Frame'){
            if($bound.ContainsKey($arg)){throw 'BAD_ELEMENT_ACTION'}
        }
    }
    if($request.action -eq 'element' -and $bound.ContainsKey('Text')){
        if($bound.Text){throw 'Use -Text -Field name|value|description'}
        $request.text=$true
    }
}

function Format-AxView($data,$lines){
    $result=[pscustomobject]$data
    $view=($lines | ForEach-Object {$_ -replace '[\p{Cc}]',' '}) -join [Environment]::NewLine
    $result | Add-Member -NotePropertyName View -NotePropertyValue $view
    $set=[System.Management.Automation.PSPropertySet]::new('DefaultDisplayPropertySet',[string[]]@('View'))
    $result | Add-Member -MemberType MemberSet -Name PSStandardMembers -Value ([System.Management.Automation.PSMemberInfo[]]@($set))
    $result
}
function Format-TreeResult($data){
    if($data -is [System.Collections.IDictionary] -and $data.Contains('snapshots')){
        $lines=@(
            'ID  Age(s)  Idle(s)  Nodes  MiB  Current  Actionable'
            $now=[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
            foreach($e in $data.snapshots){
                '{0}  {1:N0}  {2:N0}  {3}  {4:N2}  {5}  {6}' -f $e.snapshotId,(($now-$e.createdAt)/1000),(($now-$e.lastUsed)/1000),$e.nodeCount,($e.bytes/1MB),$e.current,$e.actionable
            }
            'Session {0}/{1} ({2:N2} MiB)   Global {3:N2}/{4} MiB' -f $data.snapshots.Count,$data.maxSnapshots,($data.sessionBytes/1MB),($data.globalBytes/1MB),$data.limitMiB
        )
        Format-AxView $data $lines
        return
    }
    if($data -is [System.Collections.IDictionary] -and $data.Contains('fromSnapshotId')){
        $lines=@(
            "$($data.fromSnapshotId) -> $($data.snapshotId)"
            $sum=$data.summary
            "Added $($sum.added)  Removed $($sum.removed)  Changed $($sum.changed)  Ambiguous $($sum.ambiguous)  Complete $($data.comparisonComplete)"
            foreach($item in $data['changes']){
                $mark=@{changed='~';added='+';removed='-';ambiguous='?'}[$item.type]
                "$mark [$($item['oldId']) -> $($item['id'])] $($item.role) $($item.name) $($item['value']) $($item['reason']) $($item['candidate'])"
                if($item['fields']){foreach($pair in $item.fields.GetEnumerator()){
                    '  {0}  {1} -> {2}' -f $pair.Key,(ConvertTo-Json -InputObject $pair.Value.before -Compress),(ConvertTo-Json -InputObject $pair.Value.after -Compress)
                }}
                foreach($k in 'oldPath','path','bounds'){if($item.Contains($k)){"  $k $((ConvertTo-Json -InputObject $item[$k] -Compress))"}}
            }
            if($data.Contains('nextOffset')){"Next -From $($data.fromSnapshotId) -Snapshot $($data.snapshotId) -Offset $($data.nextOffset)"}
        )
        Format-AxView $data $lines
        return
    }
    if($data -isnot [System.Collections.IDictionary] -or !$data.Contains('snapshotId')){return ,$data}
    $lines=@(
        $source=if($null -eq $data.sourceTruncated){'unknown'}elseif($data.sourceTruncated){'truncated'}else{'complete'}
        "Source $source"
        if($data.Contains('space')){"Bounds $($data.space) (x, y, width, height)"}
        if($data.Contains('matches')){"Matches $($data.matches)  Offset $($data.offset)"}
        $items=if($data.Contains('element')){$data.element}else{$data.nodes}
        foreach($item in $items){
            $indent='  '*[Math]::Min(20,[int]$item['relativeDepth'])
            $label=@($item['role'],$item['name'],$item['value'],$item['description'],($item['states'] -join ',')) -ne $null
            "${indent}[$($item.id)] $($label -join ' ')" -replace '[\p{Cc}]',' '
            if($item.Contains('bounds')){
                $rect=$item.bounds
                if($null -eq $rect){"$indent  Bounds unavailable"}
                else{"$indent  ($($rect.x), $($rect.y), $($rect.width), $($rect.height))"}
            }
            if($item.Contains('path')){"  Path $($item.path -join ' > ')"}
        }
        if($data.Contains('text')){$data.text -replace '[\p{Cc}]',' '}
        foreach($next in $data['continuations']){
            $node=if($null -ne $next['node']){"-Node $($next.node) "}else{''}
            "  $($next.reason)  ${node}-Offset $($next.offset)  Remaining $($next.remaining)"
        }
        if($data.Contains('nextOffset')){"  Next -Offset $($data.nextOffset)"}
    )
    $result=[pscustomobject]$data
    $result | Add-Member -NotePropertyName View -NotePropertyValue ($lines -join [Environment]::NewLine)
    $set=[System.Management.Automation.PSPropertySet]::new('DefaultDisplayPropertySet',[string[]]@('snapshotId','captured','sourceTruncated','outputTruncated','View'))
    $result | Add-Member -MemberType MemberSet -Name PSStandardMembers -Value ([System.Management.Automation.PSMemberInfo[]]@($set))
    $result
}
