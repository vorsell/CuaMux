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
