# Separate installation layouts keep the WinForms handoff and native checks independent.
function Copy-WinFormsTestInstallation([string]$Root,[string]$Test,[string]$Library) {
    Copy-PanelHostFiles -Root $Root -Test $Test -Library $Library
    Copy-PanelEdition -Root $Root -Destination (Join-Path $Test 'Results/bin/CuaMux.Panel/release') -Panel WinForms
}

function Copy-PanelHostFiles([string]$Root,[string]$Test,[string]$Library) {
    $apps=@('CuaMux.Client')
    if ($Library) {
        $apps+='CuaMux.Executor','CuaMux.Broker'
        if (!(Test-Path -LiteralPath $Library -PathType Leaf)) { throw 'Driver missing' }
    } else { $apps+='CuaMux.MockExecutor' }
    Copy-Item -LiteralPath @((Join-Path $PSScriptRoot 'Cu.psm1'),(Join-Path $PSScriptRoot 'Cu.Output.ps1'),(Join-Path $PSScriptRoot 'Cu.Windows.ps1')) -Destination (Join-Path $test 'Scripts')
    foreach ($app in $apps) {
        $sub="Results/bin/$app/release"
        $dest=Join-Path $test $sub
        [void][IO.Directory]::CreateDirectory($dest)
        Get-ChildItem -LiteralPath (Join-Path $root $sub) -File | Where-Object Extension -in '.dll','.json','.exe' |
            Copy-Item -Destination $dest
    }
}

# Both editions use the same authenticated child path. Always start with an empty tree.
function Copy-PanelEdition([string]$Root,[string]$Destination,[ValidateSet('Qt','WinForms')][string]$Panel='Qt') {
    if (Test-Path -LiteralPath $Destination) { throw "Panel destination already exists: $Destination" }
    if ($Panel -eq 'Qt') {
        $lab=Join-Path $Root 'Results/PanelQt'
        Copy-QtTestInstallation -Manifest (Join-Path $lab 'Ninja/install_manifest.txt') -InstallRoot (
            Join-Path $lab 'Install') -Destination $Destination -PanelOnly
        return
    }
    $source=Join-Path $Root 'Results/bin/CuaMux.Panel.WinForms/release'
    [void][IO.Directory]::CreateDirectory($Destination)
    foreach ($name in 'CuaMux.Panel.exe','CuaMux.Panel.dll','CuaMux.Panel.deps.json','CuaMux.Panel.runtimeconfig.json',
        'CuaMux.Panel.Core.dll','CuaMux.Platform.dll','CuaMux.Platform.Windows.dll','CuaMux.Contracts.dll','CuaMux.Transport.dll') {
        Copy-Item -LiteralPath (Join-Path $source $name) -Destination $Destination -ErrorAction Stop
    }
    Copy-Item -LiteralPath (Join-Path $source 'Languages') -Destination $Destination -Recurse -ErrorAction Stop
}

function Invoke-WinFormsTestHandoff([string]$Root,[string]$Client) {
    $checks = Join-Path $root 'Results/bin/CuaMux.PanelTests/release'
    foreach ($name in 'CuaMux.PanelTests.dll','CuaMux.PanelTests.runtimeconfig.json','CuaMux.PanelTests.deps.json','CuaMux.Panel.dll','CuaMux.Panel.Core.dll') {
        Copy-Item -LiteralPath (Join-Path $checks $name) -Destination $client
    }
    dotnet (Join-Path $client 'CuaMux.PanelTests.dll') --test-handoff
}

# Use only the files from this CMake installation, with relative plugin paths intact.
function Copy-QtTestInstallation([string]$Manifest,[string]$InstallRoot,[string]$Destination,[switch]$PanelOnly) {
    $prefix=(Resolve-Path -LiteralPath $InstallRoot -ErrorAction Stop).Path + '\'
    $installed=@{}
    foreach ($file in Get-Content -LiteralPath $Manifest -Encoding utf8) {
        $path=[IO.Path]::GetFullPath($file)
        if (!$path.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase) -or
            !(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Invalid CMake installation entry $file" }
        $relative=$path.Substring($prefix.Length)
        if ($installed.ContainsKey($relative)) { throw "Duplicate install entry $relative" }
        $installed[$relative]=$path
    }
    $required=@('CuaMux.Panel.exe','Qt6Core.dll','Qt6Gui.dll','Qt6Widgets.dll','platforms\qwindows.dll','qt.conf',
        'imageformats\qico.dll','Languages\En.json','Languages\Zh.json')
    foreach ($status in 'Standby','Idle','Active','Paused','Stopped') {
        foreach ($badge in '','Broker','Pending','Warning') { $required+="Assets\Icons\$status$badge.ico" }
    }
    if ($PanelOnly) { $installed.Remove('CuaMux.Panel.Qt.Tests.exe') }
    else { $required+='CuaMux.Panel.Qt.Tests.exe' }
    foreach ($file in $required) {
        if (!$installed.ContainsKey($file)) { throw "Missing native dependency $file" }
    }
    foreach ($file in $installed.Keys) {
        if ($file -notin $required -and $file -notmatch '^Languages\\(?:[^\\]+\\)?[^\\]+\.json$') {
            throw "Unexpected native dependency $file"
        }
    }
    if (Test-Path -LiteralPath $Destination) {
        foreach ($existing in Get-ChildItem -LiteralPath $Destination -File -Recurse -Force) {
            $relative=[IO.Path]::GetRelativePath($Destination,$existing.FullName)
            if (!$installed.ContainsKey($relative)) { throw "Unexpected native test file $relative" }
        }
    }
    foreach ($file in $installed.Keys) {
        $target=Join-Path $Destination $file
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        [IO.File]::Copy($installed[$file],$target,$true)
    }
}
