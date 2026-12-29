#!/usr/bin/env bash
# No root or network restore. --x11 also builds the isolated Xvfb executor.
set -euo pipefail
umask 077
x11=0
if [[ $# == 1 && $1 == --x11 ]]; then x11=1
elif [[ $# != 0 ]]; then echo "Usage: Build-Linux.sh [--x11]" >&2; exit 2; fi
[[ $(uname -s) == Linux && $EUID != 0 ]] || { echo "Use an ordinary Linux login." >&2; exit 2; }
cd "$(dirname "$(realpath "$0")")/.."
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false
export DOTNET_CLI_HOME="$PWD/Results/CliHome"
work="$PWD/Results/Linux"
mkdir -p "$work/feed"
[[ -z $(ls -A "$work/feed") ]] || { echo "The offline NuGet source must be empty" >&2; exit 2; }
exec 9>"$work/build.lock"
flock -n 9 || { echo "Another build is running" >&2; exit 2; }
for exe in /proc/[0-9]*/exe; do
    image=$(readlink "$exe" || :)
    case "$image" in
        "$PWD/Results/bin/"CuaMux.*) echo "Stop the running CuaMux instance first." >&2; exit 2 ;;
    esac
done
for project in Source/CuaMux.Client Tests/CuaMux.MockExecutor Tests/CuaMux.CoreTests; do
    dotnet build "$project/${project#*/}.csproj" --configuration Release --disable-build-servers \
        --source "$work/feed" -p:NuGetAudit=false -warnaserror
done
if [[ $x11 == 1 ]]; then
    dotnet build Source/Platforms/Linux/CuaMux.Executor.Linux/CuaMux.Executor.Linux.csproj -c Release --disable-build-servers \
        --source "$work/feed" -p:NuGetAudit=false -warnaserror
    gcc -Wall -Wextra -Werror -O2 -std=c11 -fPIC -shared -Wl,-z,relro,-z,now,-z,defs \
        Source/Platforms/Linux/CuaMux.Platform.Linux/X11.c -o "$work/libcuamux_x11.so" -lxcb -lxcb-res -lxcb-keysyms
    for role in CuaMux.Client CuaMux.Executor.Linux; do
        install -m 0755 "$work/libcuamux_x11.so" "Results/bin/$role/release/"
    done
fi
Results/bin/CuaMux.CoreTests/release/CuaMux.CoreTests
cmake -S Source/CuaMux.Panel.Qt -B "$work/Qt" -G Ninja -DCMAKE_BUILD_TYPE=Release \
    -DCUAMUX_BUILD_PANEL=ON -DBUILD_TESTING=ON
cmake --build "$work/Qt" -j "${CMAKE_BUILD_PARALLEL_LEVEL:-3}"
QT_QPA_PLATFORM=offscreen ctest --test-dir "$work/Qt" --output-on-failure --no-tests=error
cmake --install "$work/Qt" --prefix "$PWD/Results/bin/CuaMux.Panel/release"
echo "Built Linux Manager + Qt. Simulation is the default. X11 lab built: $x11"
