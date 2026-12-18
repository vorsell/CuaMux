function Get-TcmMac($runtime,[string]$s){
    $utf8=[Text.Encoding]::UTF8
    [Convert]::ToHexString([Security.Cryptography.HMACSHA256]::HashData($utf8.GetBytes($runtime.Key),$utf8.GetBytes($s))).ToLowerInvariant()
}

function Assert-TcmResponse($r){
    if(!$r){throw 'MANAGER_OFFLINE'}
    if(!$r.ok){throw ($r | ConvertTo-Json -Depth 10 -Compress)}
}

function Get-TcmReadBudget([long]$deadline,[int]$seconds){
    if(!$deadline){return [timespan]::FromSeconds($seconds)}
    $left=$deadline-[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
    if($left -le 0){throw [TimeoutException]::new('START_TIMEOUT')}
    return [timespan]::FromMilliseconds([Math]::Min([long]($seconds*1000),$left))
}

function Invoke-TcmRequest($client,$request,[int]$ms=350,[long]$deadline=0){
    $runtime=$client.Runtime
    $cfg=$runtime.Config
    $utf8=[Text.UTF8Encoding]::new($false)
    $name='tcm-'+(Get-TcmMac $runtime 'pipe').Substring(0,32)
    $request.owner=$client.OwnerKey
    $request.context=$client.Context
    $proof=$null
    $pipe=[IO.Pipes.NamedPipeClientStream]::new('.',$name,[IO.Pipes.PipeDirection]::InOut,[IO.Pipes.PipeOptions]::Asynchronous,[Security.Principal.TokenImpersonationLevel]::Identification)
    try{
        try{$pipe.Connect($ms)}catch [TimeoutException]{return $null}catch{
            $cause=$_.Exception.GetBaseException()
            if($cause -isnot [UnauthorizedAccessException] -and $cause.HResult -ne 0x80070005 -and
               !($cause -is [ComponentModel.Win32Exception] -and $cause.NativeErrorCode -eq 5)){throw}
            throw (@{ok=$false;error='IPC_ACCESS_DENIED';details=@{
                stage='connect';dispatched=$false;action=$request.action
                hint='Check caller sandbox restrictions and named pipe permissions. Verify access with cu status.'
            }} | ConvertTo-Json -Compress)
        }
        $r=[IO.StreamReader]::new($pipe,$utf8)
        $w=[IO.StreamWriter]::new($pipe,$utf8)
        $w.AutoFlush=$true
        $nonce=New-TcmRandomHex
        $w.WriteLine($nonce)
        $line=$r.ReadLineAsync().WaitAsync((Get-TcmReadBudget $deadline 5)).GetAwaiter().GetResult()
        if(!$line -or $line.Length -ne 128){throw 'BAD_IPC_CHALLENGE'}
        $challenge=$line.Substring(0,64)
        if($line.Substring(64) -cne (Get-TcmMac $runtime ('server:'+$nonce+$challenge))){throw 'UNTRUSTED_SERVER'}
        if($client.Contains('AgentPath')){$proof=Add-TcmProof $client $request}
        $raw=ConvertTo-Json -InputObject $request -Compress -Depth 24
        if($raw.Length -gt 524000){throw 'REQUEST_TOO_LARGE'}
        $w.WriteLine((Get-TcmMac $runtime ('request:'+$challenge+$raw))+$raw)
        $pipeSeconds=[Math]::Max([int]$cfg.requestSeconds,[int]$cfg.maxWaitSeconds)+15
        if($request.action -in 'control','request','elevate','start'){$pipeSeconds=[Math]::Max($pipeSeconds,[int]$cfg.requests.timeoutSeconds+20)}
        $line=$r.ReadLineAsync().WaitAsync((Get-TcmReadBudget $deadline $pipeSeconds)).GetAwaiter().GetResult()
        if(!$line){throw 'CONNECTION_LOST_OUTCOME_UNKNOWN'}
        $reply=$line | ConvertFrom-Json -AsHashtable -Depth 35
        if($client.Contains('AgentPath')){Save-TcmCapability $client $reply}
        return $reply
    }finally{if($proof){$proof.Dispose()};$pipe.Dispose()}
}
