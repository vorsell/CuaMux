#!/usr/bin/env bash
# Run from the user's active Xfce/Xorg login. No synthetic input.
set -euo pipefail
umask 077
[[ $(uname -s) == Linux && $EUID != 0 && $# == 2 && -f $1 ]] || exit 2
case "$2" in --read|--conflict|--keys) ;; *) exit 2 ;; esac
lib=$(realpath "$1")
[[ ${XDG_SESSION_TYPE-} == x11 && ${XDG_CURRENT_DESKTOP-} == XFCE && -z ${WAYLAND_DISPLAY-} &&
   ${DISPLAY-} =~ ^:[0-9]+$ && -f ${XAUTHORITY-} && -n ${XDG_SESSION_ID-} ]] || exit 2
[[ $(loginctl show-session "$XDG_SESSION_ID" -p Active --value) == yes &&
   $(loginctl show-session "$XDG_SESSION_ID" -p LockedHint --value) == no ]] || exit 2
cd "$(dirname "$(realpath "$0")")/../.."
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false
export DOTNET_CLI_HOME="$PWD/Results/CliHome"
out="$PWD/Results/bin/CuaMux.XorgTests/release"
mkdir -p Results/Xorg/feed
exec 9>Results/Xorg/test.lock
flock -n 9 || exit 3
[[ -z $(ls -A Results/Xorg/feed) ]] || exit 3
for exe in /proc/[0-9]*/exe; do
    image=$(readlink "$exe" || :)
    case "$image" in "$PWD/Results/bin/"CuaMux.*) echo "Busy installation" >&2; exit 3 ;; esac
done
dotnet build Tests/CuaMux.XorgTests -c Release --disable-build-servers --source "$PWD/Results/Xorg/feed" -p:NuGetAudit=false -warnaserror -v:q
gcc -Wall -Wextra -Werror -O2 -std=c11 -fvisibility=hidden -fPIC -shared -Wl,-z,relro,-z,now,-z,defs \
    Tests/CuaMux.XorgTests/Seat.c -o "$out/libcuamux_xorg_test.so" -lxcb -lxcb-res -lxcb-keysyms -lsystemd
GDK_BACKEND=x11 NO_AT_BRIDGE=0 timeout 160s "$out/CuaMux.XorgTests" "$lib" "$2"
