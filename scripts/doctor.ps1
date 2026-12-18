# Default inspection never starts a Manager and never provisions runtime files.
function Get-TcmDoctor($root,$cfg,[bool]$live){
    $seconds=Get-TcmStartupSeconds $cfg
    $binaryOK=(Test-Path -LiteralPath $cfg.spacesd -PathType Leaf) -and (Get-FileHash -LiteralPath $cfg.spacesd).Hash -eq $cfg.sha256
    if(!$cfg.node -or !(Test-Path -LiteralPath $cfg.node -PathType Leaf)){throw 'NODE_NOT_FOUND: set TCM_NODE to node.exe (24.12+).'}
    $ver=& $cfg.node -v
    $sdkExists=Test-Path -LiteralPath $cfg.sdk -PathType Leaf
    $sdkVersion=$null
    $package=Join-Path (Split-Path (Split-Path $cfg.sdk)) 'package.json'
    if(Test-Path -LiteralPath $package -PathType Leaf){
        try{$sdkVersion=(Get-Content -Raw -LiteralPath $package | ConvertFrom-Json).version}catch{}
    }
    Push-Location -LiteralPath $root
    try{
        & $cfg.node --input-type=module -e "import('./src/win32.ts').catch(()=>process.exitCode=1)"
        $nativeOK=$LASTEXITCODE -eq 0
    }finally{Pop-Location}
    $passed=$nativeOK -and $binaryOK -and $sdkExists -and [version]$ver.TrimStart('v') -ge [version]'24.12.0'
    $manager='offline'
    $compatibility=$null
    $privilege=$null
    $backend=$null
    $runtime=$null
    try{
        if($live -and $passed){$runtime=New-TcmRuntime $root $cfg}
        elseif(Test-Path -LiteralPath "$root/.runtime/ipc.key" -PathType Leaf){
            $key=[IO.File]::ReadAllText("$root/.runtime/ipc.key").Trim()
            if($key -cnotmatch '^[0-9a-f]{64}\z'){throw 'BAD_IPC_KEY'}
            $runtime=@{Key=$key;Config=$cfg;Mutex=$null}
        }
        if($runtime){
            $client=New-TcmClient $runtime 'doctor' $true 'doctor' ''
            if($live -and $passed){Start-TcmIfNeeded $client}
            $action=if($live -and $passed){'wake'}else{'status'}
            $reply=Invoke-TcmRequest $client @{action=$action}
            if($live -and $passed){Assert-TcmResponse $reply}
            if($reply -and $reply.ok){
                $manager=$reply.data['state'] ?? 'running'
                $privilege=$reply.data['privilege']
                $backend=$reply.data['backend']
                $compatibility=$reply.data['compatibility']
                if(!$compatibility -and $manager -ne 'standby'){$manager='update_required'}
            }elseif($reply){$manager=$reply.error}
        }
    }catch{
        if($live){throw}
        $manager=if($_.Exception.Message -match 'IPC_ACCESS_DENIED'){'access_denied'}else{'unavailable'}
    }finally{if($runtime -and $runtime.Mutex){$runtime.Mutex.Dispose()}}
    $portBusy=$null
    try{$portBusy=@([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners() | ForEach-Object Port) -contains $cfg.port}
    catch [System.Management.Automation.MethodInvocationException]{Write-Warning 'PORT_CHECK_UNAVAILABLE: cannot enumerate TCP listeners.'}
    [pscustomobject]@{node=$ver;nativeWindows=$nativeOK;sdkExists=$sdkExists;sdkVersion=$sdkVersion;binaryHashOK=$binaryOK;port=$cfg.port;portBusy=$portBusy;managerLogs="$root\logs";cuaLogs=$cfg.cuaLogs
        startupSeconds=$seconds;manager=$manager;backend=$backend;privilege=$privilege;compatibility=$compatibility;checksPassed=($passed -and (!$live -or $null -ne $compatibility))}
}
