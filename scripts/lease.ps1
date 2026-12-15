function New-TcmClient($runtime,[string]$Owner,[bool]$ownerProvided,[string]$Context,[string]$Session){
    if($ownerProvided){$source='parameter'}
    elseif($null -ne $env:TCM_OWNER){$Owner=$env:TCM_OWNER;$source='TCM_OWNER'}
    elseif($null -ne $env:TCM_OWNER_ENV){
        $source=$env:TCM_OWNER_ENV
        if($source -cnotmatch '^[A-Za-z_][A-Za-z0-9_]*\z'){throw 'BAD_OWNER_ENV'}
        $Owner=[Environment]::GetEnvironmentVariable($source)
        if([string]::IsNullOrWhiteSpace($Owner)){throw 'MISSING_OWNER_ENV'}
    }
    elseif($null -ne $env:CODEX_THREAD_ID){$Owner=$env:CODEX_THREAD_ID;$source='CODEX_THREAD_ID'}
    else{$Owner='ps:'+$PID+':'+(Get-Process -Id $PID).StartTime.ToFileTimeUtc();$source='process'}
    if([string]::IsNullOrWhiteSpace($Owner) -or $Owner.Length -gt 512 -or $Owner -match '[\x00-\x1f\x7f]'){throw 'BAD_OWNER'}
    if(!$Context){$Context='default'}
    if($Context -cnotmatch '^[a-zA-Z0-9_-]{1,100}\z'){throw 'BAD_CONTEXT'}
    $ownerKey=Get-TcmMac $runtime ('owner:v1:'+$Owner)
    return @{
        Runtime=$runtime;OwnerKey=$ownerKey;OwnerTag=$ownerKey.Substring(0,24)
        Source=$source;Context=$Context;Session=$Session
    }
}

function Get-TcmLeasePath($client,[string]$label=$client.Context){
    $hash=Get-TcmMac $client.Runtime ('lease:v2:'+$client.OwnerKey+':'+$label)
    Join-Path $client.Runtime.Directory ('lease-'+$hash.Substring(0,32)+'.dat')
}

function Read-TcmLease($client,[string]$label=$client.Context){
    $path=Get-TcmLeasePath $client $label
    if(!(Test-Path -LiteralPath $path)){throw 'NO_CONTEXT: check cu owner or acquire first'}
    if((Get-Item -LiteralPath $path -Force).LinkType){throw 'UNSAFE_LEASE_PATH'}
    $secret=ConvertTo-SecureString ([IO.File]::ReadAllText($path))
    $lease=ConvertFrom-SecureString $secret -AsPlainText | ConvertFrom-Json -AsHashtable
    if($lease.owner -cne $client.OwnerKey -or $lease.context -cne $label){throw 'SCOPE_MISMATCH'}
    if($client.Session -and $client.Session -ne $lease.session){throw 'SESSION_MISMATCH'}
    return $lease
}

function Release-TcmLeases($client){
    $mutex=$client.Runtime.Mutex
    Enter-TcmBoot $mutex (Get-TcmStartupSeconds $client.Runtime.Config)
    try{
        $state=Invoke-TcmRequest $client @{action='sessions'}
        Assert-TcmResponse $state
        $credentials=@(foreach($entry in $state.data){
            if(!(Test-Path -LiteralPath (Get-TcmLeasePath $client $entry.context))){continue}
            $proof=Read-TcmLease $client $entry.context
            if($proof.session -ceq $entry.session){$proof}
        })
        $response=Invoke-TcmRequest $client @{action='release-many';credentials=$credentials}
        Assert-TcmResponse $response
        foreach($proof in $credentials){
            if($response.data.released -contains $proof.session -and (Read-TcmLease $client $proof.context).session -ceq $proof.session){
                [IO.File]::Delete((Get-TcmLeasePath $client $proof.context))
            }
        }
        return $response.data
    }finally{$mutex.ReleaseMutex()}
}

function New-TcmLease($client,$q){
    $leasePath=Get-TcmLeasePath $client
    $mutex=$client.Runtime.Mutex
    Enter-TcmBoot $mutex (Get-TcmStartupSeconds $client.Runtime.Config)
    try{
        if(Test-Path -LiteralPath $leasePath){
            $old=Read-TcmLease $client
            $state=Invoke-TcmRequest $client @{action='sessions'}
            Assert-TcmResponse $state
            if(@($state.data | Where-Object { $_.session -eq $old.session }).Count -gt 0){throw 'CONTEXT_IN_USE'}
        }
        $r=Invoke-TcmRequest $client $q
        Assert-TcmResponse $r
        $creds=@{}
        foreach($p in 'instance','session','lease','token','owner','context'){$creds[$p]=$r.data[$p]}
        try{
            $blob=ConvertTo-SecureString (ConvertTo-Json $creds -Compress) -AsPlainText -Force | ConvertFrom-SecureString
            [IO.File]::WriteAllText($leasePath,$blob,[Text.UTF8Encoding]::new($false))
        }catch{
            $failure=Get-TcmDiskFailure $_.Exception 'lease' $leasePath
            $released=$null
            try{$released=Invoke-TcmRequest $client ($creds+@{action='release'})}catch{if(!$failure){throw}}
            if(!$failure){throw}
            $failure.details.releaseConfirmed=[bool]($released -and $released.ok)
            throw ($failure | ConvertTo-Json -Compress)
        }
        $r.data.owner=$client.OwnerTag
        $null=$r.data.Remove('token');$null=$r.data.Remove('lease')
        return $r.data
    }finally{$mutex.ReleaseMutex()}
}

function Remove-TcmLease($client,[string]$session){
    $leasePath=Get-TcmLeasePath $client
    $mutex=$client.Runtime.Mutex
    Enter-TcmBoot $mutex (Get-TcmStartupSeconds $client.Runtime.Config)
    try{
        if((Test-Path -LiteralPath $leasePath) -and (Read-TcmLease $client).session -eq $session){[IO.File]::Delete($leasePath)}
    }finally{$mutex.ReleaseMutex()}
}
