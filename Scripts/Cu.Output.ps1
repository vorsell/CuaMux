# Local presentation and image options. These helpers never open a client or acquire credentials.
function Get-CuaMuxHelp {
    @'
cu help | version | start | status | doctor [-Live] | config
cu windows | waitWindow [-Session ID] [-Visible] [-AllowMinimized] | acquire | reserve | bind -Session ID -WindowId ID
cu rebind -Session ID -WindowId ID -ConfirmAction | owner | info | sessions | heartbeat | release
cu info [-IdentityFile PATH|-NoResume|-Shared -Session ID] | identity -ExportTo PATH
cu launch APP -ConfirmAction  (ordinary app alias in Config/Applications.local.json)
cu shot [-Preset small|medium|large] [-Format png|jpeg] [-Quality 1..100] [-Cursor]
        [-Region X,Y,W,H] [-FrameMaxAgeSeconds N] [-Save [PATH] [-PassThru]]  (default in memory)
cu click | doubleClick | drag | scroll | movePointer [-Foreground] [-Frame ID] -X X -Y Y
        [-Space screenshot|window|client|screen|normalized] [-AfterShot]
cu type | press | setValue | activate | moveWindow | resize | minimize | maximize | restore
cu close [-WindowId ID -ProcessId PID] [-Approval ID]  (default: confirm ticket, then resubmit)
Use click -Foreground -Modifiers ctrl only with a coordinate left click. No modified double clicks.
cu waitFocus | waitPointerInside | waitChange | waitStable | run -Steps ARRAY
cu tree | snapshots | find | snapshot | element | diff -Against ID [-AgainstNode OLD [-Node NEW]] [-Summary] [-Paths]
cu find [-AutomationId ID] [-Actions ACTION,...] [-Field name|value|automationId|actions -Search TEXT [-Regex]]
cu dropSnapshot -Id ID | clearSnapshots [-IncludeCurrent]
cu results | result -Id ID [-Page N] [-Offset N -Count N] | dropResult -Id ID | clearResults
cu run -Steps ARRAY | task -Id ID [-Save [-Directory PATH -BaseName Step -StartIndex 1 -Digits 3] [-PassThru]]
cu settings read|save|apply [-Setting KEY] [-Changes HASHTABLE -Version N] | assist
cu stop [-IncludeSelf] [-NoWaitForOthers] [-RejectNewTasks] | stop -Now
cu clearQueue | tasks | history [-Mine|-Session ID|-All]
cu pause [-Mine|-Session ID|-All] [-Pending hold|reject|cancel|drain] [-InFlight step|finish|cancel]
cu resume [-Mine|-Session ID|-All] [-IncludeInput] | emergency | standby | wake | gui | stop [-WhenNoSessions [-IdleSeconds N] | -Cancel]
cu restart -Epoch N -ConfirmAction | request | requests | confirm | review | withdraw | revoke | brokerStop
-Full expands display only. -Paged stores one result for cu result. -Json emits the requested object.
'@
}

function Get-CuaMuxCapture([Collections.IDictionary]$Options,[bool]$IncludeRegion) {
    $step=@{action='capture'}
    if ($Options.ContainsKey('Preset')) {
        if ($Options.ContainsKey('MaxDimension')) { throw 'DUPLICATE_IMAGE_SIZE' }
        $step.maxDimension=@{small=640;medium=1280;large=1920}[$Options.Preset]
    }
    foreach($prop in 'Region','MaxDimension','Quality','Format','Cursor','FrameMaxAgeSeconds') {
        if (!$Options.ContainsKey($prop) -or ($prop -eq 'Region' -and !$IncludeRegion)) {continue}
        $value=$Options[$prop]
        if ($prop -eq 'Format') { $value=$value.ToLowerInvariant() }
        if ($value -is [switch]) { $value=$value.IsPresent }
        $step[$prop.Substring(0,1).ToLowerInvariant()+$prop.Substring(1)]=$value
    }
    return $step
}
function Test-CuaMuxSavePath([string]$Target,[bool]$Jpeg) {
    if (!$Target) {return}
    $file=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Target)
    $ext=[IO.Path]::GetExtension($file)
    if (($Jpeg -and $ext -notin '.jpg','.jpeg') -or (!$Jpeg -and $ext -ne '.png')) {throw 'IMAGE_EXTENSION_MISMATCH'}
    if ([IO.File]::Exists($file) -or [IO.Directory]::Exists($file)) { throw 'DESTINATION_EXISTS' }
}
function Receive-CuaMuxImages($Envelope,$Result,$Target,$Save,$PassThru,$Directory,$BaseName,[long]$First,$Digits,$Numbered) {
    # Share one sequence per directory and base name even for mixed PNG and JPEG writers.
    $numbered=$Numbered -or @($Result.captures).Count -gt 1
    $gate=$null
    $locked=$false
    try {
        if ($Save -and $numbered -and !$Target) {
            $folder=if ($Directory) {$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Directory)}
                else {$Envelope.reply.screenshotFolder}
            if (!$folder -or ![IO.Path]::IsPathFullyQualified($folder)) {throw 'INVALID_SCREENSHOT_FOLDER'}
            $name=[IO.Path]::GetFullPath([IO.Path]::Combine($folder,$BaseName)).ToUpperInvariant()
            $key=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($name)))
            $gate=[Threading.Mutex]::new($false,"CuaMux-Captures-$key")
            try {$locked=$gate.WaitOne(10000)} catch [Threading.AbandonedMutexException] {$locked=$true}
            if (!$locked) {throw 'SAVE_BUSY'}
        }
        Write-CuaMuxImages $Envelope $Result $Target $Save $PassThru $Directory $BaseName $First $Digits $numbered
    } finally {
        if ($locked) {$gate.ReleaseMutex()}
        if ($gate) {$gate.Dispose()}
    }
}

function Write-CuaMuxImages($Envelope,$Result,$Target,$Save,$PassThru,$Directory,$BaseName,[long]$First,$Digits,$Numbered) {
    $bytes=[Convert]::FromBase64String($Envelope.base64)
    $items=@($Result.captures)
    if (!$Result.captures) {throw 'MISSING_IMAGE_MANIFEST'}
    if ($Target -and $items.Count -ne 1) {throw 'INVALID_SAVE_COUNT'}
    $next=$First
    $numbered=$Numbered -or $items.Count -gt 1
    if ($Save -and !$Target) {
        $folder=if ($Directory) {$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Directory)}
                else {$Envelope.reply.screenshotFolder}
        if (!$folder -or ![IO.Path]::IsPathFullyQualified($folder)) {throw 'INVALID_SCREENSHOT_FOLDER'}
        [void][IO.Directory]::CreateDirectory($folder)
        if ($numbered) {
            $used=[Collections.Generic.HashSet[long]]::new()
            if ($First -lt 0) {$next=1L}
            $pattern='^'+[regex]::Escape($BaseName)+'-([0-9]{1,15})\.(?:png|jpg|jpeg)$'
            foreach ($file in [IO.Directory]::EnumerateFiles($folder)) {
                if ([IO.Path]::GetFileName($file) -match $pattern) {
                    [void]$used.Add([long]$Matches[1])
                    if ($First -lt 0) {$next=[Math]::Max($next,[long]$Matches[1]+1L)}
                }
            }
        }
    }
    $offset=0
    foreach ($item in $items) {
        if ($item.offset -ne $offset -or $item.byteLength -le 0 -or $item.byteLength -gt ($bytes.Length-$offset)) {
            throw 'INVALID_IMAGE_MANIFEST'
        }
        if (!$Save -or $PassThru) {
            $data=[Convert]::ToBase64String($bytes,$offset,$item.byteLength)
            if ($items.Count -eq 1) { $Result | Add-Member -NotePropertyName base64 -NotePropertyValue $data }
            else { $item | Add-Member -NotePropertyName base64 -NotePropertyValue $data }
        }
        if ($Save) {
            try {
                if (!$item.frame -or $item.mediaType -notin 'image/jpeg','image/png') { throw 'NO_REAL_FRAME' }
                $ext=if ($item.mediaType -eq 'image/jpeg') {'.jpg'} else {'.png'}
                if ($Target) { Test-CuaMuxSavePath $Target ($ext -eq '.jpg') }
                for ($attempt=0; $attempt -lt 256; $attempt++) {
                    if ($numbered) {while ($used.Contains($next)) {$next++}}
                    $path=if ($Target) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Target) }
                          elseif ($numbered) {Join-Path $folder ($BaseName+'-'+$next.ToString("D$Digits")+$ext)}
                          else {Join-Path $folder ((Get-Date -Format 'yyyyMMdd-HHmmss-fff')+'-'+$item.frame.id+$ext)}
                    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
                    try {
                        $out=[IO.File]::Open($path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
                        break
                    } catch [IO.IOException] {
                        if (!$numbered -or ![IO.File]::Exists($path) -or $attempt -eq 255) {throw}
                        $next++
                    }
                }
                try { $out.Write($bytes,$offset,$item.byteLength) } finally { $out.Dispose() }
                if ($numbered) { $item | Add-Member -NotePropertyName number -NotePropertyValue $next; $next++ }
                $item | Add-Member -NotePropertyName path -NotePropertyValue $path
                if ($items.Count -eq 1) { $Result | Add-Member -NotePropertyName path -NotePropertyValue $path }
            } catch {
                $item | Add-Member -NotePropertyName saveError -NotePropertyValue $_.Exception.Message
                if ($items.Count -eq 1) {throw}
            }
        }
        $offset+=$item.byteLength
    }
    if ($offset -ne $bytes.Length) {throw 'INVALID_IMAGE_MANIFEST'}
}

function Set-CuaMuxPreview($Result) {
    if ($null -eq $Result -or $Result -is [array]) {return}
    if ($Result.base64 -or $Result.tree -or $Result.captures) {
        $fields='taskId','steps','snapshot','frame','frameActionable','frameActionableReason','frameToWindow','path'
    } elseif ($Result.nodes) {
        $fields='snapshotId','actionable','total','matches','offset','nextOffset'
    } elseif ($Result.changes) {
        $fields='from','to','total','counts','nextOffset'
    } else {return}
    $display=[Management.Automation.PSPropertySet]::new('DefaultDisplayPropertySet',[string[]]$fields)
    $Result | Add-Member -MemberType MemberSet -Name PSStandardMembers -Value ([Management.Automation.PSMemberInfo[]]@($display))
}
