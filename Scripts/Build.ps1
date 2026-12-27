# Build and check the source tree, then publish one complete panel to the fixed
# sibling path used by the Manager. No running instance is restarted or migrated.
#Requires -Version 7.2
[CmdletBinding()]
param(
    [ValidateSet('Qt','WinForms')][string]$Panel='Qt',
    [string]$QtRoot=$env:Qt6_ROOT,[string]$BuildTools,[string]$Kits,
    [switch]$AllowIsolatedTests
)
$ErrorActionPreference='Stop'
if (!$IsWindows) {throw 'Use the standalone CMake tests outside Windows.'}
$root=Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Build.Guard.ps1')
. (Join-Path $PSScriptRoot 'Panel.Install.ps1')

if ($Panel -eq 'Qt') {
    & (Join-Path $PSScriptRoot 'Test-PanelQt.ps1') -QtRoot $QtRoot -BuildTools $BuildTools -Kits $Kits -AllowIsolatedTests:$AllowIsolatedTests
} else {
    & (Join-Path $PSScriptRoot 'Test-Offline.ps1') -AllowIsolatedTests:$AllowIsolatedTests
}
$base=Join-Path $root 'Results/bin/CuaMux.Panel'
$active=Join-Path $base 'release'
foreach ($path in 'Results','Results/bin','Results/bin/CuaMux.Panel','Results/bin/CuaMux.Panel/release') {
    $dir=Join-Path $root $path
    if ((Test-Path -LiteralPath $dir) -and ((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Refusing linked output directory $dir"
    }
}
$id=[guid]::NewGuid().ToString('N')
$stage=Join-Path $base "stage-$id"
$previous=Join-Path $base "previous-$id"
Copy-PanelEdition -Root $root -Destination $stage -Panel $Panel
Assert-CuaMuxBuildIdle -Root $root -AllowIsolatedTests:$AllowIsolatedTests
if (Test-Path -LiteralPath $active) {
    if (!(Test-Path -LiteralPath (Join-Path $active 'CuaMux.Panel.exe') -PathType Leaf) -and
        (Get-ChildItem -LiteralPath $active -Force)) {throw "Unexpected panel output $active"}
    # Preserve the previous, complete installation if promotion fails.
    [IO.Directory]::Move($active,$previous)
    Write-Output "Previous panel: $previous"
}
try { [IO.Directory]::Move($stage,$active) }
catch {
    if ([IO.Directory]::Exists($previous) -and ![IO.Directory]::Exists($active)) {
        [IO.Directory]::Move($previous,$active)
    }
    throw
}
Write-Output "Installed $Panel panel: $active"
