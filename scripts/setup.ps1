#requires -Version 7.2
[CmdletBinding()]
param([uri]$Proxy=$env:TCM_SETUP_PROXY,[switch]$Offline)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if(!$IsWindows){throw 'WINDOWS_REQUIRED'}
$root=Split-Path $PSScriptRoot
. "$PSScriptRoot/config.ps1"
$cfg=Get-TcmConfig $root
$expected=Get-Content -Raw -LiteralPath "$root/config/default.json" | ConvertFrom-Json
$sdkVersion='0.31.22'
$binaryUrl='https://github.com/trycua/cua/releases/download/cua-spacesd-v0.19.1/cua-spacesd-x86_64-pc-windows-msvc.exe'
function Install-TcmPackages([string[]]$options){
    if($Offline){throw 'OFFLINE_DEPENDENCIES_MISSING'}
    $flags=@('--ignore-scripts','--no-audit','--no-fund','--registry=https://registry.npmjs.org/')
    if($Proxy){$flags+=@("--proxy=$Proxy","--https-proxy=$Proxy")}
    & npm.cmd @options @flags
    if($LASTEXITCODE){throw "NPM_FAILED $LASTEXITCODE"}
}
if(!$cfg.node -or !(Test-Path -LiteralPath $cfg.node -PathType Leaf)){throw 'NODE_NOT_FOUND: install Node.js 24.12+ or set TCM_NODE'}
$ver=& $cfg.node -v
if($LASTEXITCODE -or [version]$ver.TrimStart('v') -lt [version]'24.12.0'){throw 'NODE_VERSION_REQUIRED: 24.12+'}
Push-Location -LiteralPath $root
try{
    # Do not rebuild an existing dependency tree or replace user-selected files.
    if(!(Test-Path -LiteralPath "$root/node_modules")){
        Install-TcmPackages @('ci')
    }elseif(!(Test-Path -LiteralPath "$root/node_modules/koffi/package.json")){
        throw 'INCOMPLETE_DEPENDENCIES: run npm ci --ignore-scripts in the project root'
    }
    if(!(Test-Path -LiteralPath $cfg.sdk -PathType Leaf)){
        $sub='node_modules/@trycua/cua/dist/index.js'
        if($cfg.sdk -ne [IO.Path]::GetFullPath($sub,$root)){throw "SDK_NOT_FOUND $($cfg.sdk)"}
        Install-TcmPackages @('install','--prefix',"$root/tools/sdk",'--no-save','--package-lock=false',"@trycua/cua@$sdkVersion")
        $cfg=Get-TcmConfig $root
    }
    if(!(Test-Path -LiteralPath $cfg.spacesd -PathType Leaf)){
        if($Offline -or $cfg.spacesd -ne [IO.Path]::GetFullPath($expected.spacesd,$root) -or $cfg.sha256 -ne $expected.sha256){
            throw "SPACESD_NOT_FOUND $($cfg.spacesd)"
        }
        if([Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64'){throw 'SET_PLATFORM_SPECIFIC_SPACESD_AND_SHA256'}
        $dir=[IO.Directory]::CreateDirectory("$root/tools")
        $temp=Join-Path $dir.FullName ("spacesd-"+[guid]::NewGuid().ToString('N')+".partial")
        $web=@{Uri=$binaryUrl;OutFile=$temp;TimeoutSec=240}
        if($Proxy){$web.Proxy=$Proxy}
        Invoke-WebRequest @web
        if((Get-FileHash -LiteralPath $temp).Hash -ne $cfg.sha256){throw "UNEXPECTED_SPACESD_BINARY $temp"}
        [IO.File]::Move($temp,$cfg.spacesd,$false)
    }
    if((Get-FileHash -LiteralPath $cfg.spacesd).Hash -ne $cfg.sha256){throw 'UNEXPECTED_SPACESD_BINARY'}
    $local=Join-Path $root 'config/user.local.json'
    if(!$Offline -and !(Test-Path -LiteralPath $local)){
        [IO.File]::Copy("$root/config/example.local.json",$local,$false)
    }
    $report=& "$PSScriptRoot/cu.ps1" doctor
    if($report.sdkVersion -ne $sdkVersion){Write-Warning "Tested with SDK $sdkVersion, found $($report.sdkVersion)"}
    Import-Module "$PSScriptRoot/cu.psm1" -Global
    $report
}finally{Pop-Location}
