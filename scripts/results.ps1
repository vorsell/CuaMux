function Format-TcmPage($page){
    if($page.Contains('results')){
        return (@(foreach($r in $page.results){"$($r.resultId)  $($r.action)  $($r.totalChars) chars  $($r.totalPages) pages"}) -join [Environment]::NewLine)
    }
    if(!$page.Contains('resultId')){
        if($page.Contains('reason')){return "$($page.reason) (not cached)" + [Environment]::NewLine + $page.text}
        return $page.text
    }
    $id=$page.resultId
    $lines=@(
        "$id  $($page.action)  $($page.totalChars) chars  $($page.totalPages) pages"
        if($page.Contains('hits')){
            "Matches on this response: $($page.hits.Count)"
            foreach($hit in $page.hits){"[$($hit.page):$($hit.offset) +$($hit.length)] $($hit.text)"}
            if($page.Contains('nextSkip')){"More matches: repeat search with -Skip $($page.nextSkip)"}
        }else{
            "Page $($page.page)  Offset $($page.offset)  Count $($page.count)"
            $page.text
            if($page.Contains('nextOffset')){"Next: cu result -Id $id -Page $($page.page) -Offset $($page.nextOffset)"}
            elseif($page.Contains('nextPage')){"Next: cu result -Id $id -Page $($page.nextPage)"}
        }
    )
    return $lines -join [Environment]::NewLine
}

function Show-TcmPreview($data,$page){
    # Adapt only the outer dictionary for formatting. -Full preserves native dictionaries.
    if(!(Get-FormatData -TypeName TCM.Preview)){
        Update-FormatData -PrependPath "$PSScriptRoot/results.format.ps1xml"
    }
    $view=(Format-TcmPage $page) -replace '[\x00-\x09\x0b-\x1f\x7f-\x9f]',' '
    $id=$page['resultId']
    foreach($row in $data){
        if($null -eq $row){continue}
        if($row -is [System.Collections.IDictionary]){$row=[pscustomobject]$row}
        $members=[System.Management.Automation.PSMemberInfo[]]@(
            [System.Management.Automation.PSNoteProperty]::new('Text',$view)
            [System.Management.Automation.PSNoteProperty]::new('ResultId',$id)
        )
        $row | Add-Member -MemberType MemberSet -Name TcmPreview -Value $members
        $row.PSObject.TypeNames.Insert(0,'TCM.Preview')
        $view=''
        $row
    }
}

function Show-TcmOfflineHistory($rows,[int]$pageChars){
    # A stopped Manager has no cache. Keep offline access without silently starting a service.
    $text=($rows | ForEach-Object {ConvertTo-Json -InputObject $_ -Compress -Depth 25}) -join [Environment]::NewLine
    if($text.Length -le $pageChars){return $rows}
    $boundary=0
    for($i=0;$i -lt $pageChars -and $boundary -lt $text.Length;$i++){
        $boundary+=if([char]::IsSurrogatePair($text,$boundary)){2}else{1}
    }
    if($boundary -eq $text.Length){return $rows}
    Show-TcmPreview $rows @{reason='MANAGER_OFFLINE: use cu history -Full for all rows';text=$text.Substring(0,$boundary)}
}

function Write-TcmOutput($reply,[bool]$pagedOutput,[bool]$asJson){
    if($pagedOutput -and ($reply.data -isnot [System.Collections.IDictionary] -or !$reply.data.Contains('totalChars'))){throw 'MANAGER_UPDATE_REQUIRED'}
    if($asJson){ConvertTo-Json -InputObject $reply.data -Depth 25 -Compress}
    elseif($pagedOutput){Show-TcmPreview $reply.data $reply.data}
    elseif($reply['view']){Show-TcmPreview $reply.data $reply.view}
    else{$reply.data}
}

function Get-TcmResultRequest($bound){
    $request=@{action='result'}
    foreach($key in $bound.Keys){
        if($key -in 'Action','Owner','Context','Json','ErrorAction','Verbose','Debug','WarningAction','InformationAction','ErrorVariable','OutVariable','WarningVariable','InformationVariable','OutBuffer','PipelineVariable','ProgressAction'){continue}
        if($key -notin 'Id','Page','Offset','Count','Search','Skip','Regex','CaseSensitive','Clear','Drop'){throw 'BAD_RESULT_OPTIONS'}
        $v=$bound[$key]
        if($v -is [switch]){$v=$v.IsPresent}
        $request[$key.Substring(0,1).ToLowerInvariant()+$key.Substring(1)]=$v
    }
    return $request
}
