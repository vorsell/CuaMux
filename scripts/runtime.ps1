function New-TcmRandomHex { [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)).ToLowerInvariant() }
function Get-TcmDiskFailure($exception,$stage,$path){
    $cause=$exception.GetBaseException()
    # ERROR_DISK_FULL / ERROR_HANDLE_DISK_FULL, as HRESULT or native Win32 error.
    if($cause.HResult -notin 0x80070070,0x80070027 -and
       !($cause -is [ComponentModel.Win32Exception] -and $cause.NativeErrorCode -in 112,39)){return}
    $details=@{stage=$stage;dispatched=($stage -in 'lease','screenshot');hint='Check free space on the destination volume.'}
    if($path){$details.volume=[IO.Path]::GetPathRoot($path)}
    if($stage -eq 'start'){$details.hint='Check free space on the system and temp volumes.'}
    if($stage -eq 'screenshot'){$details.hint='Action already completed. Check free space or save a new screenshot elsewhere. Do not repeat the action.'}
    return @{ok=$false;error='DISK_FULL';details=$details}
}

function Protect-TcmRuntime([string]$runtime){
    $utf8=[Text.UTF8Encoding]::new($false)
    if(!(Test-Path -LiteralPath $runtime)){
        $null=New-Item -Path $runtime -ItemType Directory -Force
    }
    $it=Get-Item -LiteralPath $runtime -Force
    if($it.LinkType -or !$it.PSIsContainer){throw 'UNSAFE_RUNTIME_DIRECTORY'}
    $me=[Security.Principal.WindowsIdentity]::GetCurrent().User
    $acl=Get-Acl -LiteralPath $runtime
    if($acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -ne $me.Value){throw 'RUNTIME_OWNER_MISMATCH'}
    if(!$acl.AreAccessRulesProtected){
        $acl.SetAccessRuleProtection($true,$false)
        $acl.SetAccessRule([Security.AccessControl.FileSystemAccessRule]::new($me,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
        Set-Acl -LiteralPath $runtime -AclObject $acl
    }
    foreach($rule in (Get-Acl -LiteralPath $runtime).GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])){
        if($rule.AccessControlType -eq 'Allow' -and $rule.IdentityReference.Value -ne $me.Value){throw 'UNSAFE_RUNTIME_ACL'}
    }
    foreach($name in 'ipc.key'){
        $p=Join-Path $runtime $name
        if(!(Test-Path -LiteralPath $p)){
            $fs=[IO.File]::Open($p,'CreateNew','Write','None')
            try{$fs.Write($utf8.GetBytes((New-TcmRandomHex)))}finally{$fs.Dispose()}
        }
        if((Get-Item -LiteralPath $p -Force).LinkType){throw 'BAD_KEY_PATH'}
    }
}

function Get-TcmStartupSeconds($cfg){
    if(!$cfg.PSObject.Properties['startupSeconds'] -or
       ($cfg.startupSeconds -isnot [int] -and $cfg.startupSeconds -isnot [long]) -or
       $cfg.startupSeconds -lt 2 -or $cfg.startupSeconds -gt 120){throw 'BAD_STARTUP_SECONDS'}
    return [int]$cfg.startupSeconds
}
function Enter-TcmBoot($mutex,[int]$seconds){
    try{if(!$mutex.WaitOne(($seconds+1)*1000)){throw 'START_BUSY'}}catch [Threading.AbandonedMutexException]{}
}

function New-TcmRuntime([string]$root,$cfg){
    $runtime=Join-Path $root '.runtime'
    $mutex=[Threading.Mutex]::new($false,'Local\TryCuaManager-Boot-'+[Security.Principal.WindowsIdentity]::GetCurrent().User.Value)
    try{
        Enter-TcmBoot $mutex (Get-TcmStartupSeconds $cfg)
        try{Protect-TcmRuntime $runtime}catch{
            $failure=Get-TcmDiskFailure $_.Exception 'runtime' $runtime
            if($failure){throw ($failure | ConvertTo-Json -Compress)}
            throw
        }finally{$mutex.ReleaseMutex()}
        $ipc=[IO.File]::ReadAllText("$runtime/ipc.key").Trim()
        if($ipc -cnotmatch '^[0-9a-f]{64}$'){throw 'BAD_IPC_KEY'}
        return @{Root=$root;Directory=$runtime;Config=$cfg;Mutex=$mutex;Key=$ipc}
    }catch{
        $mutex.Dispose()
        throw
    }
}

function Start-TcmIfNeeded($client){
    $mutex=$client.Runtime.Mutex
    $root=$client.Runtime.Root
    $cfg=$client.Runtime.Config
    $seconds=Get-TcmStartupSeconds $cfg
    Enter-TcmBoot $mutex $seconds
    try{
        $deadline=[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()+$seconds*1000
        $proc=$null
        $last=@{stage='launcher';attempts=0}
        for($i=0;;$i++){
            $left=$deadline-[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
            if($left -le 0){break}
            $ms=[int][Math]::Min([long]150,$left)
            try{$state=Invoke-TcmRequest $client @{action='status'} $ms $deadline}
            catch [TimeoutException]{break}
            if($state){
                if($state.ok){
                    if($proc -and $client.Contains('AgentPath')){
                        $hello=Invoke-TcmRequest $client @{action='hello';claim=$claim;starter=$client['Starter'];gui=$client['GuiMode']}
                        Assert-TcmResponse $hello
                        $client.Started=$true
                    }
                    return
                }
                if($state.error -ne 'STARTING'){Assert-TcmResponse $state}
                if($state.Contains('details')){$last=$state.details}
            }elseif($i -eq 0){
                try{
                    $start=[Diagnostics.ProcessStartInfo]::new()
                    $start.FileName=$cfg.node
                    $start.WorkingDirectory=$root
                    $start.UseShellExecute=$false
                    $start.CreateNoWindow=$true
                    $start.WindowStyle='Hidden'
                    $start.ArgumentList.Add('src/server.ts')
                    $start.ArgumentList.Add("$deadline")
                    # These settings belong to this SDK host, not the calling shell.
                    foreach($key in @($start.Environment.Keys)){if($key -like 'CUA_*'){$null=$start.Environment.Remove($key)}}
                    $start.Environment['CUA_HOME']=Join-Path $cfg.cuaLogs 'sdk'
                    $start.Environment['CUA_TELEMETRY']='0'
                    $start.Environment['DO_NOT_TRACK']='1'
                    $start.Environment['NO_PROXY']='127.0.0.1,localhost'
                    if($client.Contains('AgentPath')){
                        $claim=New-TcmRandomHex
                        $start.Environment['TCM_BOOT_CLAIM']=$claim
                    }else{$null=$start.Environment.Remove('TCM_BOOT_CLAIM')}
                    $start.Environment['TCM_LAUNCH_CONFIG']=ConvertTo-Json -InputObject $cfg -Depth 12 -Compress
                    $proc=[Diagnostics.Process]::Start($start)
                }catch{
                    $failure=Get-TcmDiskFailure $_.Exception 'start' $null
                    if($failure){throw ($failure | ConvertTo-Json -Compress)}
                    throw 'MANAGER_SPAWN_FAILED'
                }
            }elseif($proc -and $proc.HasExited){
                throw (@{ok=$false;error='START_FAILED';details=$last} | ConvertTo-Json -Depth 8 -Compress)
            }
            $left=$deadline-[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
            if($left -gt 0){Start-Sleep -Milliseconds ([int][Math]::Min([long]100,$left))}
        }
        throw (@{ok=$false;error='START_TIMEOUT';details=$last;startupSeconds=$seconds} | ConvertTo-Json -Depth 8 -Compress)
    }finally{$mutex.ReleaseMutex()}
}
