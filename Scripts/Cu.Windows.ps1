# Only this host can resolve the local apphost and protect per-login credentials.
function Get-CuaMuxClientPath {
    if (!$IsWindows) { throw 'UNSUPPORTED_PLATFORM' }
    Join-Path $PSScriptRoot '../Results/bin/CuaMux.Client/release/CuaMux.Client.exe'
}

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

function Get-CuaMuxCachePath([string]$Owner) {
    if (!$IsWindows) { return $null }
    $login=[Diagnostics.Process]::GetCurrentProcess().SessionId
    $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes("$login/$Owner")))
    return [IO.Path]::GetFullPath((Join-Path $PSScriptRoot "../Results/Identities/$hash.dpapi"))
}
