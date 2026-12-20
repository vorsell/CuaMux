# Each credential is scoped to this module instance. Use cu identity and -Identity to resume explicitly.
$script:Identities = [Collections.Generic.Dictionary[string,securestring]]::new([StringComparer]::Ordinal)

function cu {
    [CmdletBinding(PositionalBinding=$false)]
    param(
        [Parameter(Mandatory,Position=0)][string]$Action,
        [Parameter(Position=1)][string]$Target,
        [ValidateSet('off','tray','window')][string]$Gui,
        [string]$Owner, [string]$Context = 'default', [string]$Name,
        [securestring]$Identity, [switch]$Reset, [string]$Session,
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
        [int]$Depth, [int]$MaxChildren, [string]$Frame, [int]$X, [int]$Y, [int]$ToX, [int]$ToY,
        [int]$Width, [int]$Height, [int]$DurationMs, [string]$Key, [string[]]$Modifiers, [string]$Text,
        [string]$Button, [string]$Direction, [int]$Amount, [int[]]$Region, [int]$MaxDimension, [switch]$Save
    )
    if (-not $Owner) {
        $Owner = if ($env:CUAMUX_OWNER) { $env:CUAMUX_OWNER } elseif ($env:CODEX_THREAD_ID) { $env:CODEX_THREAD_ID } else { "shell-$PID" }
    }
    if ($Reset) { [void]$script:Identities.Remove($Owner) }
    if (!$Identity -and $script:Identities.ContainsKey($Owner)) { $Identity = $script:Identities[$Owner] }
    if ($Action -eq 'identity') {
        if ($Identity) { return $Identity.Copy() }
        if (!$Reset) { throw 'NO_IDENTITY' }
        return
    }
    $exe = Join-Path $PSScriptRoot '../Results/bin/CuaMux.Client/release/CuaMux.Client.exe'
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'BUILD_RELEASE_FIRST' }
    $caller = @{owner=$Owner;context=$Context}
    if ($Name) { $caller.name=$Name }
    if ($Identity) { $caller.credential = [Net.NetworkCredential]::new('', $Identity).Password }
    $command = @{action=if ($Action -eq 'brokerStop') {'brokerStop'} else {$Action.ToLowerInvariant()}}
    if (!$PSBoundParameters.ContainsKey('TimeoutMs') -and (($Action -eq 'start' -and $Elevated) -or
        $Action -in 'confirm','review','request')) { $command.timeoutMs=120000 }
    foreach ($key in 'Gui','Target','Session','LeaseSeconds','TimeoutMs','Steps','Queue','TtlSeconds','Foreground','Id','Paged','Page','Offset','Count','Search','Regex','CaseSensitive','Skip','AfterSeconds','IdleSeconds','At','Cancel','IncludeInput','Epoch','Kind','DurationSeconds','MaxOperations','Deny','Wait','All','ProcessId','ProbeMode','Against','Node','Role','Depth','MaxChildren','Elevated','Abilities','Version','Notification') {
        if (!$PSBoundParameters.ContainsKey($key)) { continue }
        $value = $PSBoundParameters[$key]
        if ($value -is [switch]) { $value = $value.IsPresent }
        if ($key -eq 'Abilities') { $value=[string[]]@($value | ForEach-Object { $_.ToLowerInvariant() }) }
        if ($key -in 'Gui','Kind','ProbeMode','Notification' -or ($Action -eq 'gui' -and $key -eq 'Target')) { $value = $value.ToLowerInvariant() }
        if ($key -eq 'At') { $value = $value.ToString('o') }
        $command[$key.Substring(0,1).ToLowerInvariant()+$key.Substring(1)] = $value
    }
    if ($Save -and ($Action -ne 'shot' -or $Queue)) { throw 'SAVE_REQUIRES_SYNC_SHOT' }
    if ($Action -eq 'shot' -and $Target -and !$Save) { throw 'USE_SAVE_FOR_PATH' }
    if ($Save) { $command.Remove('target') }
    if ($Snapshot -and $Action -in 'snapshot','diff','find') { $command.id=$Snapshot }
    $operations = @('click','press','type','setValue','scroll','drag','activate','minimize','maximize','restore',
        'move','resize','close','scrollControl','keyDown','keyUp','mouseDown','mouseUp','probe')
    $operation = $operations | Where-Object { $_ -eq $Action }
    if ($Action -eq 'shot' -and ($Region -or $MaxDimension)) { $operation='capture' }
    if ($operation) {
        $step=@{action=$operation}
        foreach ($prop in 'Snapshot','Element','Frame','X','Y','ToX','ToY','Width','Height','DurationMs',
            'Key','Modifiers','Text','Button','Direction','Amount','Region','MaxDimension','Foreground') {
            if (!$PSBoundParameters.ContainsKey($prop)) { continue }
            $v=$PSBoundParameters[$prop]
            if ($v -is [switch]) { $v=$v.IsPresent }
            $step[$prop.Substring(0,1).ToLowerInvariant()+$prop.Substring(1)]=$v
        }
        $command.Remove('foreground')
        $command.action='run'
        $command.steps=@($step)
    }
    $info = [Diagnostics.ProcessStartInfo]::new($exe,'--stdio')
    $info.CreateNoWindow = $true
    $info.UseShellExecute = $false
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.StandardInputEncoding = $info.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
    $process = [Diagnostics.Process]::Start($info)
    try {
        $data = ConvertTo-Json -InputObject @{identity=$caller;command=$command} -Depth 16 -Compress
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
    if (!$envelope.reply.ok) {
        $failure = [InvalidOperationException]::new([string]$envelope.reply.code)
        if ($null -ne $envelope.reply.data) { $failure.Data['detail'] = $envelope.reply.data }
        throw $failure
    }
    $result = $envelope.reply.data
    if ($Action -eq 'stop' -and $result.online -eq $false) { [void]$script:Identities.Remove($Owner) }
    if ($Save) {
        if (!$envelope.base64 -or !$result.frame) { throw 'NO_REAL_FRAME' }
        $path=if ($Target) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Target) }
              else {
                  $folder=$envelope.reply.screenshotFolder
                  if (!$folder -or ![IO.Path]::IsPathFullyQualified($folder)) {throw 'INVALID_SCREENSHOT_FOLDER'}
                  Join-Path $folder ((Get-Date -Format 'yyyyMMdd-HHmmss-fff') + '-' + $result.frame.id + '.png')
              }
        $path=[IO.Path]::GetFullPath($path)
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
        $bytes=[Convert]::FromBase64String($envelope.base64)
        $output=[IO.File]::Open($path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
        try { $output.Write($bytes,0,$bytes.Length) } finally { $output.Dispose() }
        $result | Add-Member -NotePropertyName path -NotePropertyValue $path
    } elseif ($envelope.base64) {
        $result | Add-Member -NotePropertyName base64 -NotePropertyValue $envelope.base64
        if (!$Full -and !$Json) {
            $display = [Management.Automation.PSPropertySet]::new('DefaultDisplayPropertySet',[string[]]@('taskId','steps','snapshot','frame'))
            $result | Add-Member -MemberType MemberSet -Name PSStandardMembers -Value ([Management.Automation.PSMemberInfo[]]@($display))
        }
    }
    if ($Action -in 'start','status','doctor','wake','gui') {
        $result | Add-Member -NotePropertyName instance -NotePropertyValue $envelope.instance
    }
    if ($Json) { return ConvertTo-Json -InputObject $result -Depth 32 -Compress }
    return $result
}
Export-ModuleMember -Function cu
