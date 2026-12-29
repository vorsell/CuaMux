#!/usr/bin/env python3
"""Exercise the real Linux Manager with isolated config, synthetic targets and a private panel."""
import argparse
import base64
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
import os
from pathlib import Path
import shutil
import signal
import socket
import subprocess
import sys
import tempfile
import time

from CuLinux import ROOT, Client, image


def check(ok, message):
    if not ok:
        raise RuntimeError(message)


def wait(probe, what, seconds=12):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        value = probe()
        if value:
            return value
        time.sleep(.15)
    raise TimeoutError(what)


def send(client, action, **options):
    reply = client.send(action, **options)
    check(reply["ok"], f"{action} failed: {reply['code']}")
    return reply.get("data", {})


def processes(root):
    paths = {str(image(root, name)): name for name in PROGRAMS}
    for entry in Path("/proc").glob("[0-9]*/exe"):
        try:
            path = os.readlink(entry)
        except OSError:
            continue
        if path in paths:
            yield int(entry.parent.name), paths[path]


def interrupt(root, pid, program):
    # Only a process from this new temporary copy. A pidfd cannot follow a reused PID.
    fd = os.pidfd_open(pid)
    try:
        check(dict(processes(root)).get(pid) == program, "Not an isolated test process")
        signal.pidfd_send_signal(fd, signal.SIGTERM)
    finally:
        os.close(fd)


def check_untrusted(root):
    audit = int(Path("/proc/self/sessionid").read_text())
    login = f"audit-{audit}" if audit != 4294967295 else f"sid-{os.getsid(0)}"
    key = f"{os.getuid()}/{login}/{image(root, HOST)}"
    address = "\0CuaMux-" + hashlib.sha256(key.encode()).hexdigest()[:32].upper()
    with socket.socket(socket.AF_UNIX) as outsider:
        outsider.settimeout(2)
        outsider.connect(address)
        # A server that accepted this Python image would wait 5s for a greeting.
        check(outsider.recv(1) == b"", "Untrusted client was accepted")
    forged = f"/run/user/{os.getuid()}/cuamux-{'0'*32} {os.getpid()} {'0'*32} {'1'*32}\n"
    probe = subprocess.run([image(root, PANEL), "--panel"], input=forged, text=True, timeout=4)
    check(probe.returncode == 3, "Unexpected parent accepted")


def panel(client, old=None, mode="window"):
    def matches():
        gui = send(client, "gui", target="status")
        check(not gui["exhausted"], gui.get("error", "Invalid panel"))
        if gui["mode"] == mode and gui["running"] and gui["pid"] != old:
            if mode == "tray" or gui["visible"]:
                return gui
    return wait(matches, "Waiting for Qt panel")


def accessible(pid):
    import gi
    gi.require_version("Atspi", "2.0")
    from gi.repository import Atspi
    Atspi.init()

    def views():
        desktop = Atspi.get_desktop(0)
        for index in range(desktop.get_child_count()):
            app = desktop.get_child_at_index(index)
            if not app or app.get_process_id() != pid:
                continue
            stack, roles = [app], set()
            for _ in range(240):
                if not stack:
                    break
                node = stack.pop()
                roles.add(node.get_role().value_nick)
                for n in range(min(64, node.get_child_count())):
                    item = node.get_child_at_index(n)
                    if item:
                        stack.append(item)
            # AT-SPI has used both BUTTON and PUSH_BUTTON. Ignore localized role labels.
            return roles if {"frame", "table", "table-cell"} <= roles and roles & {"button", "push-button"} else None
    roles = wait(views, "AT-SPI window and buttons")
    print("PASS AT-SPI frame, button, table, table cell")


def activate_tray(pid):
    from gi.repository import Gio, GLib
    bus = Gio.bus_get_sync(Gio.BusType.SESSION, None)

    def call(service, path, interface, method, args=None):
        return bus.call_sync(service, path, interface, method, args, None,
                             Gio.DBusCallFlags.NONE, 3000, None).unpack()

    def prop(service, path, interface, key):
        return call(service, path, "org.freedesktop.DBus.Properties", "Get",
                    GLib.Variant("(ss)", (interface, key)))[0]

    def item():
        items = prop("org.kde.StatusNotifierWatcher", "/StatusNotifierWatcher",
                     "org.kde.StatusNotifierWatcher", "RegisteredStatusNotifierItems")
        for entry in items:
            service, _, suffix = entry.partition("/")
            # GNOME may delimit the object path with @. Pin activation to the unique
            # bus name so that a newly acquired well-known name cannot receive it.
            service = service.removesuffix("@")
            if not service:
                continue
            def dbus(method, value):
                return call("org.freedesktop.DBus", "/org/freedesktop/DBus",
                            "org.freedesktop.DBus", method, GLib.Variant("(s)", (value,)))[0]
            try:
                unique = dbus("GetNameOwner", service)
                if dbus("GetConnectionUnixProcessID", unique) == pid:
                    return unique, "/" + (suffix or "StatusNotifierItem")
            except GLib.Error:
                continue

    service, path = wait(item, "StatusNotifierItem registration")
    interface = "org.kde.StatusNotifierItem"
    check(prop(service, path, interface, "Status") == "Active", "Inactive tray")
    check(prop(service, path, interface, "IconPixmap"), "No tray pixmap")
    check(prop(service, path, interface, "Menu") != "/", "No tray menu")
    call(service, path, interface, "Activate", GLib.Variant("(ii)", (0, 0)))


def headless(root):
    saved = os.environ.copy()
    try:
        for key in ("WAYLAND_DISPLAY", "DISPLAY", "QT_QPA_PLATFORM"):
            os.environ.pop(key, None)
        owner = Client(root)
        send(owner, "start", gui="off")
        send(owner, "gui", target="show")
        def rejected():
            gui = send(owner, "gui", target="status")
            return gui.get("error") == "DISPLAY_REQUIRED" and gui["exhausted"] and not gui["running"]
        wait(rejected, "Missing display")
        check(send(owner, "status")["managerReady"], "Headless host unavailable")
        send(owner, "stop", now=True)
        wait(lambda: not list(processes(root)), "Headless exit")
        print("PASS headless startup, explicit display error and clean exit")
    finally:
        os.environ.clear()
        os.environ.update(saved)


def exercise(root, atspi, tray):
    config = root / "Config" / "Manager.local.json"
    config.parent.mkdir()
    config.write_text('{"desktop":{"library":"/not-loaded.so"}}')
    observer = Client(root)
    check(observer.send("start")["code"] == "LINUX_DESKTOP_UNSUPPORTED", "Desktop request did not fail closed")
    config.write_text("{}")
    check(not send(observer, "doctor")["online"], "Manager was already running")
    actors = [Client(root, name=f"Test {i}") for i in (1, 2)]
    with ThreadPoolExecutor(max_workers=2) as pool:
        status = list(pool.map(lambda c: send(c, "start", gui="off"), actors))
    check(all(s["simulated"] and s["managerReady"] and not s["driverReady"] for s in status), "Bad readiness")
    managers = [pid for pid, name in processes(root) if name == HOST]
    owners = [i for i, s in enumerate(status) if "Runtime" in s["access"]]
    check(len(managers) == len(owners) == 1, "Multiple Managers or runtime owners")
    active = actors[owners[0]]
    other = actors[1 - owners[0]]
    check(not other.send("stop", now=True)["ok"], "Non-owner stopped Manager")
    check(active.send("start", elevated=True)["code"] == "ELEVATION_UNAVAILABLE", "Unexpected elevation")
    check_untrusted(root)
    print("PASS concurrent startup, single owner, no elevation, untrusted peer rejection")

    windows = send(active, "windows")
    check([w["title"] for w in windows] == ["Editor", "Notes"], "Unexpected targets")
    session = send(active, "acquire", target="Editor")["session"]
    check(send(active, "pause", mine=True)["minePaused"], "Pause")
    check(not send(active, "resume", mine=True)["minePaused"], "Resume")
    capture = active.send("shot", session=session)
    check(capture["ok"] and len(base64.b64decode(capture["base64"], validate=True)) ==
          capture["attachment"]["byteLength"] > 2**20 and not capture["data"]["frameActionable"], "Mock payload")
    check(not other.send("shot", session=session)["ok"], "Session crossed owners")
    send(active, "release", session=session)
    send(active, "standby")
    check(not send(active, "status")["executorReady"], "Standby")
    send(active, "wake")
    check(send(active, "status")["executorReady"], "Wake")
    print("PASS simulated session, pause/resume, binary transfer, isolation, standby and wake")

    send(active, "gui", target="show")
    gui = panel(active)
    print("PASS panel connected via", os.environ["QT_QPA_PLATFORM"], "tray reported", gui["tray"])
    if atspi:
        accessible(gui["pid"])
    send(active, "gui", target="hide")
    panel(active, mode="tray")
    if tray:
        wait(lambda: not send(active, "gui", target="status")["visible"], "Panel still visible")
        activate_tray(gui["pid"])
        check(panel(active)["pid"] == gui["pid"], "Unexpected replacement on tray activation")
        print("PASS registered system tray icon, menu and activation")
    else:
        send(active, "gui", target="show")
    gui = panel(active)
    send(active, "gui", target="restart")
    new = panel(active, gui["pid"])
    interrupt(root, new["pid"], PANEL)
    recovered = panel(active, new["pid"])
    check(recovered["restarts"] == 1, "Panel recovery count")
    print("PASS hide/show, panel restart and reconnection after unexpected exit")

    epoch = send(active, "status")["epoch"]
    config.write_text('{"desktop":{"library":"/not-loaded.so"}}')
    check(active.send("restart", epoch=epoch, confirmAction=True)["code"] == "INVALID_CONFIG", "Bad restart")
    config.write_text("{}")
    send(active, "restart", epoch=epoch, confirmAction=True)
    wait(lambda: active.send("status")["code"] == "STALE_INSTANCE", "Old identity survived restart")
    fresh = Client(root)
    send(fresh, "start")
    gui = panel(fresh, recovered["pid"])
    check(send(fresh, "status")["sessions"] == 0, "Sessions crossed instances")
    send(fresh, "stop", now=True)
    wait(lambda: not list(processes(root)), "Orderly exit")
    print("PASS restart validation, fresh instance, stale identity rejected and clean shutdown")

    cold = Client(root)
    send(cold, "start", gui="window")
    panel(cold)
    send(cold, "wake")
    manager, = [pid for pid, name in processes(root) if name == HOST]
    interrupt(root, manager, HOST)
    wait(lambda: not list(processes(root)), "Orphaned panel or executor")
    next_client = Client(root)
    send(next_client, "start", gui="off")
    send(next_client, "stop", now=True)
    wait(lambda: not list(processes(root)), "Manager failed to retire after crash")
    print("PASS parent loss closes both children and releases endpoint")


HOST, PANEL, WORKER = PROGRAMS = ("CuaMux.Client", "CuaMux.Panel", "CuaMux.MockExecutor")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--platform", choices=("offscreen", "wayland", "xcb"), default="offscreen")
    parser.add_argument("--atspi", action="store_true", help="Inspect this test panel's AT-SPI roles")
    parser.add_argument("--tray", action="store_true", help="Test this panel's StatusNotifierItem")
    args = parser.parse_args()
    if args.platform == "offscreen" and (args.atspi or args.tray):
        parser.error("Select --platform wayland or xcb for desktop tests")
    check(sys.platform == "linux" and os.getuid() != 0, "Requires an ordinary Linux login")
    os.umask(0o077)
    os.environ["QT_QPA_PLATFORM"] = args.platform
    if args.atspi:
        os.environ["QT_LINUX_ACCESSIBILITY_ALWAYS_ON"] = "1"
    with tempfile.TemporaryDirectory(prefix="Run-", dir=ROOT / "Results" / "Linux") as directory:
        root = Path(directory)
        for name in PROGRAMS:
            shutil.copytree(image(ROOT, name).parent, image(root, name).parent)
        try:
            if args.platform == "offscreen":
                headless(root)
            exercise(root, args.atspi, args.tray)
        finally:
            for pid, name in list(processes(root)):
                try:
                    interrupt(root, pid, name)
                except ProcessLookupError:
                    pass
            wait(lambda: not list(processes(root)), "Test cleanup")


if __name__ == "__main__":
    main()
