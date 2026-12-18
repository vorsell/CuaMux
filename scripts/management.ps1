# The caller has a separate, DPAPI-protected identity. An explicit Owner is
# only a namespace, and does not import another conversation's credentials.
function Initialize-TcmCaller($client){
    $scope=if($env:CODEX_THREAD_ID){"thread:$env:CODEX_THREAD_ID"}else{"ps:$($PID):$((Get-Process -Id $PID).StartTime.Ticks)"}
    $tag=Get-TcmMac $client.Runtime ('agent:v1:'+$scope+':'+$client.OwnerKey)
    $client.AgentTag=$tag
    $client.AgentPath=Join-Path $client.Runtime.Directory ('agent-'+$tag.Substring(0,32)+'.dat')
}
function Read-TcmAgent($client,[bool]$create){
    if(!$client.Contains('AgentPath')){return}
    $path=$client.AgentPath
    if(Test-Path -LiteralPath $path){
        if((Get-Item -LiteralPath $path -Force).LinkType){throw 'UNSAFE_AGENT_PATH'}
        $secret=ConvertTo-SecureString ([IO.File]::ReadAllText($path))
        $record=ConvertFrom-SecureString $secret -AsPlainText | ConvertFrom-Json -AsHashtable
        if($record.tag -cne $client.AgentTag){throw 'CALLER_MISMATCH'}
        return $record
    }
    if(!$create){return}
    $record=@{tag=$client.AgentTag;actor=New-TcmRandomHex}
    Save-TcmAgent $client $record
    return $record
}
function Save-TcmAgent($client,$record){
    $blob=ConvertTo-SecureString (ConvertTo-Json $record -Compress) -AsPlainText -Force | ConvertFrom-SecureString
    $path=$client.AgentPath
    if((Test-Path -LiteralPath $path) -and (Get-Item -LiteralPath $path -Force).LinkType){throw 'UNSAFE_AGENT_PATH'}
    [IO.File]::WriteAllText($path,$blob,[Text.UTF8Encoding]::new($false))
}
function Add-TcmProof($client,$request){
    if(!$client.Contains('AgentPath')){return}
    $sensitive=$request.action -in 'hello','control','request','elevate','start','acquire','gui','task','manage' -or $request['queue'] -or $request['elevated']
    if($sensitive){
        $request.peerPipe=New-TcmRandomHex
        $proof=[IO.Pipes.NamedPipeServerStream]::new(('tcm-proof-'+$request.peerPipe),[IO.Pipes.PipeDirection]::InOut,1,[IO.Pipes.PipeTransmissionMode]::Byte,([IO.Pipes.PipeOptions]::Asynchronous -bor [IO.Pipes.PipeOptions]::CurrentUserOnly))
        $null=$proof.WaitForConnectionAsync()
    }else{$proof=$null}
    try{
        $record=Read-TcmAgent $client $sensitive
        if($record){
            $request.actor=$record.actor
            if($record['control']){$request.controlProof=$record.control}
        }
        return $proof
    }catch{if($proof){$proof.Dispose()};throw}
}
function Save-TcmCapability($client,$reply){
    if($reply['capability']){
        $record=Read-TcmAgent $client $false
        if(!$record){throw 'CALLER_MISMATCH'}
        $record.control=$reply.capability
        Save-TcmAgent $client $record
        $null=$reply.Remove('capability')
    }
}
function Invoke-TcmManagement($client,$bound,[string]$action){
    $ops=@(foreach($key in 'Acquire','Release','Status','List','Renew','Cancel','Deny','Confirm','Shutdown'){
        if($bound[$key]){$key.ToLowerInvariant()}
    })
    if($ops.Count -gt 1){throw 'CONFLICTING_OPERATIONS'}
    $op=if($ops.Count){$ops[0]}elseif($action -eq 'control'){'status'}else{'create'}
    $req=@{action=$action;op=$op}
    if($bound['All']){
        if(!(($action -eq 'request' -and $op -eq 'list') -or ($action -eq 'elevate' -and $op -eq 'release'))){throw 'BAD_ALL'}
        $req.all=$true
    }
    if($bound['Type']){
        if($action -ne 'request' -or $op -ne 'create'){throw 'BAD_REQUEST_TYPE'}
        $req.type=$bound['Type'].ToLowerInvariant()
    }
    if($op -in 'create','acquire'){
        foreach($key in 'Reason','DurationSeconds','MaxOperations'){
            if($bound.ContainsKey($key)){$req[$key.Substring(0,1).ToLowerInvariant()+$key.Substring(1)]=$bound[$key]}
        }
        if($bound['Abilities']){$req.abilities=@(foreach($v in $bound['Abilities']){foreach($a in $v.Split(',')){$a.Trim().ToLowerInvariant()}})}
    }elseif($bound['Reason'] -or $bound['Abilities'] -or $bound['DurationSeconds'] -or $bound['MaxOperations']){throw 'OPTIONS_REQUIRE_CREATE'}
    if($bound['RequestId']){
        if($action -ne 'request' -or $op -notin 'confirm','status','cancel','deny'){throw 'BAD_REQUEST_ACTION'}
        $req.requestId=$bound['RequestId']
    }
    $control=$action -eq 'control' -or $req['type'] -eq 'control'
    if($control -and $op -in 'create','acquire'){Start-TcmIfNeeded $client}
    if(($action -eq 'elevate' -and !$bound['All'] -and $op -ne 'shutdown') -or $req['type'] -eq 'elevation' -or
       ($control -and $op -in 'create','acquire' -and $client.Runtime.Config.management.lifetime -eq 'session')){
        $req+=Read-TcmLease $client
    }
    $reply=Invoke-TcmRequest $client $req
    Assert-TcmResponse $reply
    return ,$reply.data
}
function Invoke-TcmOperation($client,$bound,$action){
    $req=@{action=$action}
    switch($action){
        'gui' {
            $ops=@(foreach($k in 'Show','Hide','Restart','Exit'){if($bound[$k]){$k.ToLowerInvariant()}})
            if($ops.Count -gt 1){throw 'BAD_GUI_ACTION'}
            $req.op=if($ops.Count){$ops[0]}else{'show'}
            if($bound['Page']){$req.page=$bound['Page'].ToLowerInvariant()}
            if($bound['RequestId']){$req.requestId=$bound['RequestId']}
            if(($req['page'] -and $req.page -notin 'permissions','sessions','settings') -or ($req.op -ne 'show' -and ($req['page'] -or $req['requestId']))){throw 'BAD_GUI_ACTION'}
            if($req.op -eq 'show'){Start-TcmIfNeeded $client}
        }
        'manage' {
            if(!$bound['Session'] -or $bound['A'] -notin 'pause','resume','renew','release'){throw 'BAD_SESSION_ACTION'}
            $req.session=$bound['Session']
            $req.op=$bound['A'].ToLowerInvariant()
        }
        'task' {
            if(($bound['List'] -and ($bound['Id'] -or $bound['Cancel'] -or $bound['Status'])) -or ($bound['Cancel'] -and $bound['Status'])){throw 'BAD_TASK_ACTION'}
            $req.op=if($bound['List']){'list'}elseif($bound['Cancel']){'cancel'}else{'status'}
            if($req.op -ne 'list' -and !$bound['Id']){throw 'TASK_ID_REQUIRED'}
            $req.taskId=$bound['Id']
        }
        'stop' {
            $req.action='schedule'
            foreach($key in 'AfterSeconds','IdleSeconds','At','Cancel','WhenNoSessions','Elevated'){
                if($bound.ContainsKey($key)){
                    $v=$bound[$key]
                    if($v -is [switch]){if(!$v){continue};$v=$true}
                    $req[$key.Substring(0,1).ToLowerInvariant()+$key.Substring(1)]=$v
                }
            }
        }
        'pause' {
            if($bound['Policy']){$req.policy=@{finish='finish';afterStep='afterStep';cancelPending='cancelPending'}[$bound['Policy']]}
            if($bound['Drain']){$req.drain=$true}
        }
        'resume' {if($bound['IncludeInput']){$req.includeInput=$true}}
    }
    $reply=Invoke-TcmRequest $client $req
    Assert-TcmResponse $reply
    return ,$reply.data
}
