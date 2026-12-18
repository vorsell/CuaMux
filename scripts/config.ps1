# Resolve once on the launcher side. Paths are relative to the project, never the caller.
function Merge-TcmConfig($base,$custom){
    if($custom -isnot [pscustomobject]){throw 'BAD_LOCAL_CONFIG'}
    foreach($property in $custom.PSObject.Properties){
        $name=$property.Name
        if($name -cnotin $base.PSObject.Properties.Name){throw "UNKNOWN_CONFIG_KEY $name"}
        $value=$property.Value
        if($base.$name -is [pscustomobject]){Merge-TcmConfig $base.$name $value;continue}
        if($null -eq $value -or $value -isnot $base.$name.GetType()){throw "BAD_CONFIG_VALUE $name"}
        $base.$name=$value
    }
}

function Get-TcmConfig([string]$root){
    $cfg=Get-Content -Raw -LiteralPath "$root/config/default.json" | ConvertFrom-Json
    $local=Join-Path $root 'config/user.local.json'
    if(Test-Path -LiteralPath $local){Merge-TcmConfig $cfg (Get-Content -Raw -LiteralPath $local | ConvertFrom-Json)}
    foreach($key in 'node','sdk','spacesd','cuaLogs','sha256','port','screenshotDir'){
        $var='TCM_'+($key -creplace '([a-z])([A-Z])','$1_$2').ToUpperInvariant()
        $v=[Environment]::GetEnvironmentVariable($var)
        if($v){$cfg.$key=if($key -eq 'port'){[int]$v}else{$v}}
    }
    if($env:TCM_PAGE_CHARS){$cfg.results.pageChars=[int]$env:TCM_PAGE_CHARS}
    if($cfg.results.pageChars -lt 256 -or $cfg.results.pageChars -gt 100000){throw 'BAD_PAGE_CHARS'}
    if($cfg.idleAction -cnotin 'auto','standby','exit','keepAlive'){throw 'BAD_IDLE_ACTION'}
    if($cfg.chainSeconds -lt 0 -or $cfg.chainSeconds -gt 86400){throw 'BAD_CHAIN_SECONDS'}
    $m=$cfg.management
    if($m.lifetime -cnotin 'manager','session','timed' -or $m.renewal -cnotin 'manual','activity','management' -or
       $m.takeoverIdleSeconds -lt 0 -or $m.takeoverIdleSeconds -gt 2592000 -or
       $m.durationSeconds -lt 1 -or $m.durationSeconds -gt 86400){throw 'BAD_CONTROL_POLICY'}
    if($cfg.requests.confirmation -cnotin 'auto','twoStep','dialog','direct' -or
       $cfg.requests.timeoutSeconds -lt 5 -or $cfg.requests.timeoutSeconds -gt 600){throw 'BAD_CONFIRMATION'}
    $e=$cfg.elevation
    if($e.lifetime -cnotin 'manager','timed' -or $e.reuse -cnotin 'session','owner','manager' -or
       ($e.elevateOnStartup -and (!$e.enabled -or !$e.allowAtStartup)) -or $e.port -eq $cfg.port -or
       ($e.port -ne 0 -and ($e.port -lt 1024 -or $e.port -gt 65535)) -or
       $e.idleSeconds -lt 1 -or $e.idleSeconds -gt 86400 -or
       $e.maxSeconds -lt 1 -or $e.maxSeconds -gt 2592000){throw 'BAD_ELEVATION_POLICY'}
    $g=$cfg.gui
    if($g.language -cnotin 'system','zh','en' -or $g.theme -cnotin 'system','light','dark' -or
       $g.startupMode -cnotin 'tray','window' -or $g.selfPolicy -cnotin 'deny','readOnly','allow' -or
       $g.restartLimit -lt 0 -or $g.restartLimit -gt 10 -or $g.restartWindowSeconds -lt 1 -or
       $g.restartWindowSeconds -gt 3600){throw 'BAD_GUI_CONFIG'}
    if($cfg.pause.policy -cnotin 'finish','afterStep','cancelPending' -or
       $cfg.pause.whilePaused -cnotin 'queue','reject'){throw 'BAD_PAUSE_POLICY'}
    $q=$cfg.queue
    if($q.ttlSeconds -lt 1 -or $q.ttlSeconds -gt 3600 -or $q.maxTotal -lt 1 -or $q.maxTotal -gt 1024 -or
       $q.maxPerSession -lt 1 -or $q.maxPerSession -gt 1024 -or $q.resultSeconds -lt 1 -or
       $q.resultSeconds -gt 3600 -or $q.resultMiB -lt 1 -or $q.resultMiB -gt 64){throw 'BAD_QUEUE_CONFIG'}
    $ax=$cfg.accessibility
    if($ax.probeMode -cnotin 'off','async','sync'){throw 'BAD_PROBE_MODE'}
    if($ax.probeWaitMs -lt 0 -or $ax.probeWaitMs -gt 60000){throw 'BAD_PROBE_WAIT'}
    foreach($field in 'probeTimeoutMs','firstProbeTimeoutMs','asyncProbeTimeoutMs'){
        if($ax.$field -lt 100 -or $ax.$field -gt 60000){throw "BAD_PROBE_TIMEOUT $field"}
    }
    if(!$cfg.node){
        $cmd=Get-Command node.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if($cmd){$cfg.node=$cmd.Source}
    }
    if(!$cfg.sdk){
        $sub='node_modules/@trycua/cua/dist/index.js'
        $paths=@("$root/$sub","$root/tools/sdk/$sub")
        if($cfg.node){$paths+=(Join-Path (Split-Path ([IO.Path]::GetFullPath($cfg.node,$root))) $sub)}
        if($env:APPDATA){$paths+="$env:APPDATA/npm/$sub"}
        $cua=Get-Command cua.cmd -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if($cua){$paths+=(Join-Path (Split-Path $cua.Source) $sub)}
        $cfg.sdk=$paths[0]
        foreach($p in $paths){if(Test-Path -LiteralPath $p -PathType Leaf){$cfg.sdk=$p;break}}
    }
    foreach($key in 'node','sdk','spacesd','cuaLogs','screenshotDir'){
        if($cfg.$key){$cfg.$key=[IO.Path]::GetFullPath($cfg.$key,$root)}
    }
    if($cfg.sha256 -notmatch '^[0-9a-f]{64}$'){throw 'BAD_SPACESD_HASH'}
    $cfg.sha256=$cfg.sha256.ToLowerInvariant()
    if($cfg.port -lt 1024 -or $cfg.port -gt 65535){throw 'BAD_PORT'}
    return $cfg
}
