# Windows x64 build and offline tests. No Driver, host input or visible window.
[CmdletBinding()]
param([string]$QtRoot=$env:Qt6_ROOT,[string]$BuildTools,[string]$Kits,[switch]$AllowIsolatedTests)
$ErrorActionPreference='Stop'
if (!$IsWindows) { throw 'Use the standalone CMake target outside Windows.' }
if (!$QtRoot -or !(Test-Path -LiteralPath "$QtRoot/lib/cmake/Qt6/Qt6Config.cmake")) { throw 'Pass -QtRoot or set Qt6_ROOT to an MSVC Qt prefix.' }
$QtRoot=(Resolve-Path -LiteralPath $QtRoot).Path
$root=Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Panel.Install.ps1')
$lab=Join-Path $root 'Results/PanelQt'
$build=Join-Path $lab 'Ninja'
$install=Join-Path $lab 'Install'
$runtime=Join-Path $lab 'Runtime'
$managed=Join-Path $root 'Results/bin/CuaMux.ProtocolTests/release/CuaMux.ProtocolTests.dll'
$native=Join-Path $runtime 'CuaMux.Panel.Qt.Tests.exe'
$cases=Join-Path $lab 'Cases.json'
$replies=Join-Path $lab 'Replies.json'
foreach ($tool in 'ninja','cmake','ctest','dotnet') { [void](Get-Command $tool -CommandType Application) }

$vars=@{PATH=$env:PATH;QT_PLUGIN_PATH=$null;QT_QPA_PLATFORM_PLUGIN_PATH=$null;QT_QPA_PLATFORM='windows'}
if ($BuildTools -or $Kits) {
    if (!$BuildTools -or !$Kits) { throw 'Specify both -BuildTools and -Kits.' }
    $cl=Get-ChildItem "$BuildTools/VC/Tools/MSVC/*/bin/Hostx64/x64/cl.exe" | Sort-Object FullName -Descending | Select-Object -First 1
    $rc=Get-ChildItem "$Kits/bin/*/x64/rc.exe" | Sort-Object FullName -Descending | Select-Object -First 1
    if (!$cl -or !$rc) { throw 'MSVC x64 and the Windows SDK are required.' }
    $ms=$cl.Directory.Parent.Parent.Parent.FullName
    $version=$rc.Directory.Parent.Name
    $inc="$Kits\Include\$version"
    $vars.PATH="$($cl.DirectoryName);$($rc.DirectoryName);$env:PATH"
    $vars.INCLUDE="$ms\include;$inc\shared;$inc\ucrt;$inc\um;$inc\winrt"
    $vars.LIB="$ms\lib\x64;$Kits\Lib\$version\um\x64;$Kits\Lib\$version\ucrt\x64"
} elseif (!(Get-Command cl.exe -ErrorAction SilentlyContinue)) {
    throw 'Run in an x64 MSVC developer shell or pass -BuildTools and -Kits.'
}

# Refresh the baseline and verify WinForms independently, before enabling Qt dependencies.
& (Join-Path $PSScriptRoot 'Test-Offline.ps1') -AllowIsolatedTests:$AllowIsolatedTests
[void][IO.Directory]::CreateDirectory($lab)
$fixture=Join-Path $lab 'Matrix.json'
dotnet "$root/Results/bin/CuaMux.ManagerTests/release/CuaMux.ManagerTests.dll" --qt-fixture $fixture
if ($LASTEXITCODE) { throw 'Managed editors baseline failed' }
dotnet $managed --panel-export $cases
if ($LASTEXITCODE) { throw 'Managed panel export failed' }
$saved=@{}
try {
    foreach ($key in $vars.Keys) {
        $saved[$key]=[Environment]::GetEnvironmentVariable($key)
        [Environment]::SetEnvironmentVariable($key,$vars[$key])
    }
    # Ninja handles repository paths containing #. Clear old Qt package locations on a kit change.
    cmake -S "$root/Source/CuaMux.Panel.Qt" -B $build -G Ninja -DBUILD_TESTING=ON -DCUAMUX_BUILD_PANEL=ON -DCMAKE_BUILD_TYPE=Release '-UQt6*_DIR' "-DCMAKE_PREFIX_PATH=$QtRoot" "-DQt6_DIR=$QtRoot/lib/cmake/Qt6"
    if ($LASTEXITCODE) { throw 'Qt configure failed' }
    cmake --build $build --config Release --clean-first --parallel 3 | Where-Object { $_ -notmatch '^(注意: 包含文件:|Note: including file:)' }
    if ($LASTEXITCODE) { throw 'Qt build failed' }
    $deps=ninja -C $build -t deps 'PanelTests/CMakeFiles/CuaMux.Panel.Qt.Tests.dir/SessionView.cpp.obj'
    if ($LASTEXITCODE -or !($deps -match '[\\/]SessionsView\.h$')) { throw 'Ninja did not track SessionsView.h' }
    $env:PATH="$QtRoot\bin;$env:PATH"
    ctest --test-dir $build -C Release --output-on-failure --no-tests=error
    if ($LASTEXITCODE) { throw 'Native protocol self-test failed' }
    cmake --install $build --config Release --prefix $install
    if ($LASTEXITCODE) { throw 'Qt test install failed' }
    Copy-QtTestInstallation -Manifest "$build/install_manifest.txt" -InstallRoot $install -Destination $runtime
    # Do not allow SDK or PATH copies to mask missing DLLs and platform plugins.
    $env:PATH="$env:SystemRoot\System32;$env:SystemRoot"
    & $native --smoke
    if ($LASTEXITCODE) { throw 'Isolated Qt Widgets startup failed' }
    & $native --editors $fixture
    if ($LASTEXITCODE) { throw 'Settings and permissions conformance failed' }
    & $native --exchange $cases $replies
    if ($LASTEXITCODE) { throw 'Native exchange failed' }
} finally {
    foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key,$saved[$key]) }
}
dotnet $managed --panel-verify $replies
if ($LASTEXITCODE) { throw 'Native packets did not match the managed baseline' }
