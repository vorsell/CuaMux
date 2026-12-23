. (Join-Path $PSScriptRoot 'Cu.Output.ps1')

# Explicit exports are create-only. Automatic records are scoped to this installation,
# Windows login session and owner. Never send either credential through command arguments.
function Read-CuaMuxIdentity([string]$Path) {
    if (!$IsWindows) { throw 'WINDOWS_IDENTITY_REQUIRED' }
    $file = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    try {
        $item=Get-Item -LiteralPath $file -ErrorAction Stop
        if ($item.Length -gt 2097152 -or $item.PSIsContainer -or $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'INVALID_IDENTITY_FILE' }
        $secret=ConvertTo-SecureString -String ([IO.File]::ReadAllText($file)) -ErrorAction Stop
        $record=ConvertFrom-Json -InputObject ([Net.NetworkCredential]::new('',$secret).Password) -AsHashtable -ErrorAction Stop
        if (!$record.credential -or !$record.instance -or !$record.owner -or !$record.context -or !$record.session) {
            throw 'INVALID_IDENTITY_FILE'
        }
        return $record
    } catch { throw 'INVALID_IDENTITY_FILE' }
    finally { if ($secret) { $secret.Dispose() } }
}

function Write-CuaMuxIdentity([string]$Path,[hashtable]$Record) {
    if (!$IsWindows) { throw 'WINDOWS_IDENTITY_REQUIRED' }
    $file=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    $secret=ConvertTo-SecureString -String (ConvertTo-Json $Record -Compress -Depth 6) -AsPlainText -Force
    try { $bytes=[Text.Encoding]::ASCII.GetBytes((ConvertFrom-SecureString -SecureString $secret -ErrorAction Stop)) }
    finally { $secret.Dispose() }
    $out=[IO.File]::Open($file,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try { $out.Write($bytes,0,$bytes.Length) } finally { $out.Dispose() }
}

# Convert only the PowerShell surface. "move" keeps its original window meaning on the wire.
function ConvertTo-CuaMuxStep([object]$Step) {
    $copy=@{}
    if ($Step -is [Collections.IDictionary]) {
        foreach ($key in $Step.Keys) { $copy[$key]=$Step[$key] }
    } elseif ($Step -is [pscustomobject]) {
        foreach ($property in $Step.PSObject.Properties) { $copy[$property.Name]=$property.Value }
    } else { throw 'INVALID_STEP' }
    if ($copy.action -eq 'move') { throw 'AMBIGUOUS_MOVE_USE_MOVEWINDOW' }
    if ($copy.action -eq 'moveWindow') { $copy.action='move' }
    return $copy
}
$script:Identities = [Collections.Generic.Dictionary[string,securestring]]::new([StringComparer]::Ordinal)

$script:ResumedFiles=@{}
function Get-CuaMuxCachePath([string]$Owner) {
    $login=[Diagnostics.Process]::GetCurrentProcess().SessionId
    $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes("$login/$Owner")))
    return [IO.Path]::GetFullPath((Join-Path $PSScriptRoot "../Results/Identities/$hash.dpapi"))
}
function Update-CuaMuxCache([string]$Path,$Caller,$Envelope,$Action,[bool]$ClearAll) {
    $credential=if ($Envelope.credential) {$Envelope.credential} else {$Caller.credential}
    if (!$credential -or !$Envelope.instance -or $Envelope.resumeMode -ne 'automatic') {return}
    $bindings=[hashtable]::new([StringComparer]::Ordinal)
    if ($Envelope.bindings) {
        foreach ($pair in $Envelope.bindings) {$bindings[$pair.context]=$pair.session}
    }
    if ($Envelope.reply.ok) {
        if ($Action -in 'acquire','bind','rebind') {$bindings[$Caller.context]=$Envelope.reply.data.session}
        if ($Action -eq 'release') {
            if ($ClearAll) {$bindings.Clear()} else {$bindings.Remove($Caller.context)}
        }
    }
    $keys=@($bindings.Keys)
    if (!$keys.Count) {
        if ($Action -eq 'release' -and $Envelope.reply.ok -and [IO.File]::Exists($Path)) {
            $old=Read-CuaMuxIdentity $Path
            if ($old.instance -ceq $Envelope.instance -and $old.owner -ceq $Caller.owner -and
                $old.credential -ceq $Caller.credential) { [IO.File]::Delete($Path) }
        }
        return
    }
    $ctx=$keys[0]
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path))
    $temp=$Path+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
    Write-CuaMuxIdentity $temp @{owner=$Caller.owner;credential=$credential;context=$ctx;session=$bindings[$ctx]
        bindings=@(foreach($k in $keys){@{context=$k;session=$bindings[$k]}});instance=$Envelope.instance}
    try {
        if ([IO.File]::Exists($Path)) {
            if (([IO.File]::GetAttributes($Path) -band [IO.FileAttributes]::ReparsePoint)) {throw 'INVALID_IDENTITY_FILE'}
            [IO.File]::Replace($temp,$Path,[NullString]::Value)
        } else {[IO.File]::Move($temp,$Path)}
    } finally { if ([IO.File]::Exists($temp)) {[IO.File]::Delete($temp)} }
}

function cu {
    [CmdletBinding(PositionalBinding=$false)]
    param(
        [Parameter(Mandatory,Position=0)][string]$Action,
        [Parameter(Position=1)][string]$Target,
        [ValidateSet('off','tray','window')][string]$Gui,
        [string]$Owner, [string]$Context = 'default', [string]$Name,
        [securestring]$Identity, [switch]$Reset, [string]$Session,
        [string]$IdentityFile, [string]$ExportTo, [switch]$Shared, [switch]$NoResume, [string]$WindowId, [string]$Title,
        [string]$ExactName, [string]$ExactValue, [Nullable[bool]]$Interactive, [string[]]$States,
        [string]$AutomationId, [string[]]$Actions,
        [ValidateSet('name','value','automationId','actions')][string]$Field,
        [switch]$WaitForFocus, [switch]$WaitForPointerInside, [int]$IntervalMs, [int]$Samples,
        [int]$LeaseSeconds, [int]$TimeoutMs, [object[]]$Steps,
        [switch]$Queue, [int]$TtlSeconds, [switch]$Foreground, [string]$Id,
        [switch]$Paged, [int]$Page, [int]$Offset, [int]$Count, [string]$Search,
        [switch]$Regex, [switch]$CaseSensitive, [int]$Skip,
        [int]$AfterSeconds, [int]$IdleSeconds, [datetimeoffset]$At, [switch]$Cancel,
        [switch]$IncludeInput, [int]$Epoch, [string]$Kind, [int]$DurationSeconds,
        [switch]$Elevated, [string[]]$Abilities, [int]$Version, [string]$Notification,
        [int]$MaxOperations, [switch]$Deny, [switch]$Wait, [switch]$All, [switch]$Json, [switch]$Full,
        [int]$ProcessId, [ValidateSet('async','sync','off')][string]$ProbeMode,
        [string]$Snapshot, [string]$Against, [string]$Element, [string]$Node, [string]$Role,
        [int]$Depth, [int]$MaxChildren, [string]$Frame, [double]$X, [double]$Y, [double]$ToX, [double]$ToY,
        [int]$Width, [int]$Height, [int]$DurationMs, [string]$Key, [string[]]$Modifiers, [string]$Text,
        [string]$Button, [string]$Direction, [int]$Amount, [int[]]$Region, [int]$MaxDimension, [switch]$Save,
        [ValidateSet('screen','window','client','normalized','screenshot')][string]$Space,
        [ValidateSet('small','medium','large')][string]$Preset,[ValidateSet('png','jpeg')][string]$Format,
        [int]$Quality,[switch]$Cursor,[switch]$AfterShot,[switch]$PassThru,[switch]$Summary,[switch]$Paths,
        [switch]$IncludeCurrent,[switch]$WhenNoSessions,[switch]$Live,[switch]$ConfirmAction,
        [string]$AgainstNode,[switch]$AllowMinimized,[switch]$Visible,[switch]$Mine,
        [switch]$IncludeSelf,[switch]$NoWaitForOthers,[switch]$RejectNewTasks,[switch]$Now,
        [string]$Approval,[string]$Setting,[hashtable]$Changes,[ValidateRange(0,86400)][int]$FrameMaxAgeSeconds,
        [string]$Directory,[ValidatePattern('^[\p{L}\p{N}_-]{1,80}$')][string]$BaseName='Step',
        [ValidateRange(0,2147483647)][long]$StartIndex,[ValidateRange(1,10)][int]$Digits=3,
        [ValidateSet('hold','reject','cancel','drain')][string]$Pending,[ValidateSet('step','finish','cancel')][string]$InFlight
    )
    if ($Action -eq 'help') {return Get-CuaMuxHelp}
    $record=$null
    $resumeKind=$null
    if ($Shared -and (!$Session -or $Action -ne 'info' -or $IdentityFile -or $Identity)) {throw 'USE_SHARED_WITH_INFO_AND_SESSION'}
    if ($Action -eq 'move') { throw 'AMBIGUOUS_MOVE_USE_MOVEWINDOW' }
    if ($Action -eq 'find' -and $PSBoundParameters.ContainsKey('Name')) { throw 'USE_EXACTNAME_OR_SEARCH' }
    if ($ExportTo -and $Action -ne 'identity') { throw 'USE_IDENTITY_TO_EXPORT' }
    if ($PSBoundParameters.ContainsKey('IdentityFile')) {
        if (!$IdentityFile -or $Identity -or $Reset -or $ExportTo -or $All -or $Action -notin
            'info','shot','heartbeat','release','tree','snapshot','snapshots','element','find','diff',
            'click','press','type','setValue','scroll','drag','activate','minimize','maximize','restore',
            'moveWindow','resize','close','probe','run','waitFocus','waitPointerInside','waitChange','waitStable',
            'history','tasks','task','result','movePointer','doubleClick','owner','dropSnapshot','clearSnapshots') { throw 'IDENTITY_SCOPE_MISMATCH' }
        $record=Read-CuaMuxIdentity $IdentityFile
        if (($Owner -and $Owner -cne $record.owner) -or ($Session -and $Session -cne $record.session) -or
            ($PSBoundParameters.ContainsKey('Context') -and $Context -cne $record.context)) { throw 'IDENTITY_SCOPE_MISMATCH' }
        $Owner=$record.owner
        $Context=$record.context
        $Session=$record.session
        $fileKey=$record.instance+'/'+$record.session
        if ($script:ResumedFiles[$fileKey]) {$Identity=$script:ResumedFiles[$fileKey]}
        else {
            $Identity=ConvertTo-SecureString -String $record.credential -AsPlainText -Force
            $resumeKind='manual'
        }
    }
    $ownerSource=if ($record) {'identityFile'} elseif ($Owner) {'parameter'} elseif ($env:CUAMUX_OWNER) {'CUAMUX_OWNER'}
        elseif ($env:CODEX_THREAD_ID) {'CODEX_THREAD_ID'} else {'shell'}
    if (-not $Owner) {
        $Owner = if ($env:CUAMUX_OWNER) { $env:CUAMUX_OWNER } elseif ($env:CODEX_THREAD_ID) { $env:CODEX_THREAD_ID } else { "shell-$PID" }
    }
    if ($Reset) { [void]$script:Identities.Remove($Owner) }
    if (!$Identity -and !$Shared -and $script:Identities.ContainsKey($Owner)) { $Identity = $script:Identities[$Owner] }
    $cache=Get-CuaMuxCachePath $Owner
    if (!$Identity -and !$Shared -and !$NoResume -and !$Reset -and $IsWindows -and
        $Action -notin 'start','version','identity','status','doctor','gui','acquire','bind','reserve','windows','waitWindow' -and
        [IO.File]::Exists($cache)) {
        $auto=Read-CuaMuxIdentity $cache
        $bound=@($auto.bindings | Where-Object { $_.context -ceq $Context })
        if ($auto.owner -ceq $Owner -and $bound.Count -eq 1) {
            if ($Session -and $Session -cne $bound[0].session -and $Action -notin 'pause','resume','history','tasks','clearQueue') {
                throw 'IDENTITY_SCOPE_MISMATCH'
            }
            $resumeKind='automatic'
            $Identity=ConvertTo-SecureString -String $auto.credential -AsPlainText -Force
        }
    }
    if ($Action -eq 'owner') {
        $digest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($Owner))).Substring(0,12)
        if (!$Identity -and !$Session -and !$Paged) {
            $localOwner=[pscustomobject]@{source=$ownerSource;ownerDigest=$digest;context=$Context;owners=@()}
            if ($Json) {return ConvertTo-Json $localOwner -Compress}
            return $localOwner
        }
    }
    if ($Action -eq 'identity') {
        if (!$Identity) {
            if (!$Reset -or $ExportTo) { throw 'NO_IDENTITY' }
            return
        }
        if (!$ExportTo) { return $Identity.Copy() }
        $Action='info'
    }
    $exe = Join-Path $PSScriptRoot '../Results/bin/CuaMux.Client/release/CuaMux.Client.exe'
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'BUILD_RELEASE_FIRST' }
    if ($Action -eq 'version') {return [Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion}
    $caller = @{owner=$Owner;context=$Context}
    if ($Shared) { $caller.resumeKind='shared'; $caller.resumeSession=$Session }
    elseif ($resumeKind) {
        $caller.resumeKind=$resumeKind
        $caller.resumeSession=if ($record) {$record.session} else {$bound[0].session}
    }
    if ($Name) { $caller.name=$Name }
    if ($Identity) { $caller.credential = [Net.NetworkCredential]::new('', $Identity).Password }
    $canonical='clearQueue','brokerStop','waitWindow','dropSnapshot','clearSnapshots','dropResult','clearResults' | Where-Object {$_ -eq $Action}
    $command=@{action=if ($canonical) {$canonical} else {$Action.ToLowerInvariant()}}
    if ($record) { $command.session=$record.session }
    if (!$PSBoundParameters.ContainsKey('TimeoutMs') -and (($Action -eq 'start' -and $Elevated) -or
        $Action -in 'confirm','review','request')) { $command.timeoutMs=120000 }
    foreach ($key in 'Gui','Target','Session','LeaseSeconds','TimeoutMs','Steps','Queue','TtlSeconds','Foreground','Id','Paged','Page','Offset','Count','Search','Regex','CaseSensitive','Skip','AfterSeconds','IdleSeconds','At','Cancel','IncludeInput','Epoch','Kind','DurationSeconds','MaxOperations','Deny','Wait','All','ProcessId','ProbeMode','Against','Node','Role','Depth','MaxChildren','Elevated','Abilities','Version','Notification','WindowId','Title','ExactName','ExactValue','Interactive','States','AutomationId','Actions','Field','Summary','Paths','IncludeCurrent','WhenNoSessions','Live','ConfirmAction','Pending','InFlight','AllowMinimized','Visible','Mine','IncludeSelf','NoWaitForOthers','RejectNewTasks','Now','Approval','Setting','AgainstNode') {
        if (!$PSBoundParameters.ContainsKey($key)) { continue }
        $value = $PSBoundParameters[$key]
        if ($value -is [switch]) { $value = $value.IsPresent }
        if ($key -eq 'Abilities') { $value=[string[]]@($value | ForEach-Object { $_.ToLowerInvariant() }) }
        if ($key -in 'Gui','Kind','ProbeMode','Notification' -or ($Action -eq 'gui' -and $key -eq 'Target')) { $value = $value.ToLowerInvariant() }
        if ($key -in 'Field','Pending','InFlight') { $value=$value.ToLowerInvariant() }
        if ($key -eq 'Field' -and $value -eq 'automationid') { $value='automationId' }
        if ($key -eq 'Steps') {
            if ($Action -ne 'run') { throw 'STEPS_REQUIRE_RUN' }
            $value=@(foreach ($item in $Steps) { ConvertTo-CuaMuxStep $item })
        }
        if ($key -eq 'At') { $value = $value.ToString('o') }
        $command[$key.Substring(0,1).ToLowerInvariant()+$key.Substring(1)] = $value
    }
    if ($Shared) {$command.Remove('session')}
    if ($PassThru -and !$Save) { throw 'USE_SAVE_WITH_PASSTHRU' }
    if ($Changes) {
        $command.changes=@(foreach ($key in $Changes.Keys) {
            $value=$Changes[$key]
            if ($value -is [bool]) { $value=$value.ToString().ToLowerInvariant() }
            @{key=[string]$key;value=[string]$value}
        })
    }
    $numbered=$Directory -or $PSBoundParameters.ContainsKey('BaseName') -or
        $PSBoundParameters.ContainsKey('Digits') -or $PSBoundParameters.ContainsKey('StartIndex')
    if ($numbered -and (!$Save -or $Target)) { throw 'USE_NUMBERED_SAVE_OR_PATH' }
    if ($Save -and ($Queue -or ($Action -notin 'shot','run','task' -and !$AfterShot) -or $Cancel)) { throw 'SAVE_REQUIRES_IMAGE_RESULT' }
    if ($Action -eq 'shot' -and $Target -and !$Save) { throw 'USE_SAVE_FOR_PATH' }
    if ($Save -and $Target) {
        if ($Action -ne 'task' -and $Action -ne 'run') { Test-CuaMuxSavePath $Target ($Format -eq 'jpeg') }
        $command.Remove('target')
    }
    if ($Action -in 'waitWindow','launch' -and $PSBoundParameters.ContainsKey('IntervalMs')) { $command.intervalMs=$IntervalMs }
    if ($Action -eq 'element') { $command.element=$Element }
    if ($Snapshot -and $Action -in 'snapshot','diff','find','element','dropSnapshot') {
        if ($Id) { throw 'DUPLICATE_SNAPSHOT' }
        $command.id=$Snapshot
    }
    $operations = @('movePointer','doubleClick','click','press','type','setValue','scroll','drag','activate','minimize','maximize','restore',
        'moveWindow','resize','close','scrollControl','keyDown','keyUp','mouseDown','mouseUp','probe',
        'waitFocus','waitPointerInside','waitChange','waitStable')
    $operation = $operations | Where-Object { $_ -eq $Action }
    $capture=Get-CuaMuxCapture $PSBoundParameters ($Action -notin 'waitChange','waitStable')
    if ($Action -ne 'shot' -and !$AfterShot -and ($capture.Count -gt 1 -and
        ($capture.Count -gt 2 -or !$capture.region))) {throw 'IMAGE_OPTIONS_REQUIRE_SHOT'}
    if ($Action -eq 'shot' -and $capture.Count -gt 1) {$operation='capture'}
    $properties=@('Snapshot','Element','Frame','X','Y','ToX','ToY','Width','Height','DurationMs',
        'Key','Modifiers','Text','Button','Direction','Amount','Region','Space','Foreground',
        'WaitForFocus','WaitForPointerInside','IntervalMs','Samples')
    if (!$operation) {
        foreach ($prop in $properties) {
            if (!$PSBoundParameters.ContainsKey($prop)) {continue}
            if ($prop -eq 'Frame' -and $Action -in 'element','find','snapshot') { $command.projection=$Frame;continue }
            if ($prop -eq 'Region' -and $AfterShot) {continue}
            if ($prop -eq 'Snapshot' -and $Action -in 'snapshot','diff','find','element','dropSnapshot') {continue}
            if ($prop -eq 'Element' -and $Action -eq 'element') {continue}
            if ($prop -eq 'IntervalMs' -and $Action -in 'waitWindow','launch') {continue}
            throw "INVALID_PARAMETER_FOR_ACTION_$prop"
        }
    } else {
        if ($Id -or $command.target) {throw 'USE_ELEMENT_OR_NAMED_PARAMETER'}
        $step=if ($operation -eq 'capture') {$capture} else {@{action=$operation}}
        foreach ($prop in $properties) {
            if (!$PSBoundParameters.ContainsKey($prop)) { continue }
            if ($prop -eq 'Region' -and $AfterShot -and $operation -notin 'waitChange','waitStable') {continue}
            $v=$PSBoundParameters[$prop]
            if ($prop -eq 'Space') {$v=$v.ToLowerInvariant()}
            if ($v -is [switch]) { $v=$v.IsPresent }
            $step[$prop.Substring(0,1).ToLowerInvariant()+$prop.Substring(1)]=$v
        }
        $command.Remove('foreground')
        $command.action='run'
        $command.steps=@(ConvertTo-CuaMuxStep $step)
    }
    if ($AfterShot) {
        if ($command.action -ne 'run' -or !$command.steps -or
            $command.steps.action -contains 'close') {throw 'INVALID_AFTER_SHOT'}
        $command.steps+=@($capture)
    }
    if ($Save -and $command.action -eq 'run') {
        $shots=@($command.steps | Where-Object { $_.action -eq 'capture' })
        if (!$shots.Count -or ($Target -and $shots.Count -ne 1)) { throw 'INVALID_SAVE_COUNT' }
        if ($Target) {Test-CuaMuxSavePath $Target ($shots[0].format -eq 'jpeg')}
    }
    $info = [Diagnostics.ProcessStartInfo]::new($exe,'--stdio')
    $info.CreateNoWindow = $true
    $info.UseShellExecute = $false
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.StandardInputEncoding = $info.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
    $process = [Diagnostics.Process]::Start($info)
    try {
        $invocation=@{identity=$caller;command=$command}
        if ($record) { $invocation.instance=$record.instance }
        if ($resumeKind -eq 'automatic') { $invocation.instance=$auto.instance }
        $data = ConvertTo-Json -InputObject $invocation -Depth 16 -Compress
        $process.StandardInput.WriteLine($data)
        $process.StandardInput.Close()
        $raw = $process.StandardOutput.ReadToEnd()
        $process.WaitForExit()
        if (!$raw) { throw 'CLIENT_UNAVAILABLE' }
        $envelope = ConvertFrom-Json -InputObject $raw -Depth 32
    } finally { $process.Dispose() }
    if ($envelope.credential) {
        $script:Identities[$Owner] = ConvertTo-SecureString -String $envelope.credential -AsPlainText -Force
    }
    if ($record -and $envelope.credential) {$script:ResumedFiles[$fileKey]=$script:Identities[$Owner]}
    if (!$NoResume -and $IsWindows -and !$Shared -and ($resumeKind -or $Action -in 'acquire','rebind','bind','release')) {
        try {Update-CuaMuxCache $cache $caller $envelope $Action $All.IsPresent}
        catch { Write-Warning 'Automatic session record could not be updated. Keep this client open.' }
    }
    if (!$envelope.reply.ok) {
        $failure = [InvalidOperationException]::new([string]$envelope.reply.code)
        if ($null -ne $envelope.reply.data) { $failure.Data['detail'] = $envelope.reply.data }
        throw $failure
    }
    $result = $envelope.reply.data
    if ($Action -eq 'owner' -and !$Paged) {
        $result | Add-Member -NotePropertyName source -NotePropertyValue $ownerSource
        $result | Add-Member -NotePropertyName ownerDigest -NotePropertyValue $digest
    }
    if ($ExportTo) {
        if (!$result.session -or !$envelope.instance -or !$caller.credential) { throw 'NO_IDENTITY' }
        Write-CuaMuxIdentity $ExportTo @{owner=$Owner;context=$Context;session=$result.session;instance=$envelope.instance;credential=$caller.credential}
        return
    }
    if ($Action -eq 'restart' -or ($Action -eq 'stop' -and $result.online -eq $false)) { [void]$script:Identities.Remove($Owner) }
    if ($envelope.base64) {
        try {
            $first=if ($PSBoundParameters.ContainsKey('StartIndex')) {$StartIndex} else {-1}
            Receive-CuaMuxImages $envelope $result $Target $Save $PassThru $Directory $BaseName $first $Digits $numbered
        } catch { $_.Exception.Data['completed']=$result; throw }
    }
    if (!$Full -and !$Json) {Set-CuaMuxPreview $result}
    if ($Action -in 'start','status','doctor','wake','gui') {
        $result | Add-Member -NotePropertyName instance -NotePropertyValue $envelope.instance
    }
    if ($Json) { return ConvertTo-Json -InputObject $result -Depth 32 -Compress }
    return $result
}
# This unique entry remains callable when another module owns the cu alias.
${function:Invoke-CuaMux} = $function:cu
Export-ModuleMember -Function cu,Invoke-CuaMux
