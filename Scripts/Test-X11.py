#!/usr/bin/env python3
"""Opt-in X11 acceptance. Never send input on an inherited display."""
import argparse
import base64
import ctypes as ct
from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import shutil
import signal
import subprocess
import sys
import tempfile
import time
from CuLinux import Client, image, ROOT

PROGRAMS = ('CuaMux.Client', 'CuaMux.Executor.Linux', 'CuaMux.Panel')
TITLE = 'CuaMux X11 Counter'


def check(ok, message):
    if not ok:
        raise RuntimeError(message)


def wait(probe, message):
    end = time.monotonic() + 8
    while time.monotonic() < end:
        if probe():
            return
        time.sleep(.1)
    raise TimeoutError(message)


def send(client, action, **options):
    reply = client.send(action, **options)
    check(reply['ok'], f"{action}: {reply.get('code')}")
    return reply['data']


def target():
    import gi
    gi.require_version('Gtk', '3.0')
    gi.require_version('Gdk', '3.0')
    from gi.repository import Gtk, Gdk, GLib
    w = Gtk.Window(title=TITLE)
    w.set_default_size(450, 320)
    w.move(50, 90)
    layout = Gtk.Fixed()
    w.add(layout)
    button = Gtk.Button(label='Test Counter')
    button.set_size_request(200, 70)
    layout.put(button, 20, 20)
    entry = Gtk.Entry()
    entry.set_size_request(300, 45)
    layout.put(entry, 20, 110)
    pad = Gtk.DrawingArea()
    pad.set_size_request(380, 120)
    pad.add_events(Gdk.EventMask.BUTTON_PRESS_MASK | Gdk.EventMask.BUTTON_RELEASE_MASK |
                   Gdk.EventMask.SCROLL_MASK | Gdk.EventMask.BUTTON_MOTION_MASK |
                   Gdk.EventMask.SMOOTH_SCROLL_MASK)
    layout.put(pad, 20, 180)

    def event(_, e):
        if e.type in (Gdk.EventType.BUTTON_PRESS, Gdk.EventType.BUTTON_RELEASE, Gdk.EventType.SCROLL):
            print(e.type.value_nick, int(e.x), int(e.y), flush=True)
        return False
    pad.connect('event', event)
    entry.connect('changed', lambda e: print('value-ok' if e.get_text() == 'verified' else 'edit', flush=True))
    button.connect('clicked', lambda *_: print('CLICK', flush=True))
    w.connect('key-press-event', lambda _, e: print('F8-down', flush=True) if e.keyval==Gdk.KEY_F8 else False)
    w.connect('key-release-event', lambda _, e: print('F8-up', flush=True) if e.keyval==Gdk.KEY_F8 else False)
    w.connect('destroy', Gtk.main_quit)
    w.show_all()
    print('ready', flush=True)
    GLib.timeout_add_seconds(120, lambda: Gtk.main_quit() or False)
    Gtk.main()


def verify_display(display):
    # Do not start the WM or test window until the server has been verified.
    check(display.startswith(':') and display[1:].isdigit(), 'Local display required')
    import socket
    import struct
    client = socket.socket(socket.AF_UNIX)
    with client:
        client.connect('/tmp/.X11-unix/X' + display[1:])
        pid, uid, _ = struct.unpack('3i', client.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12))
    check(uid == os.getuid() and os.readlink(f'/proc/{pid}/exe') == '/usr/bin/Xvfb', 'Not Xvfb')


def trigger(display):
    verify_display(display)
    x = ct.CDLL('libX11.so.6')
    xt = ct.CDLL('libXtst.so.6')
    x.XOpenDisplay.restype = ct.c_void_p
    d = ct.c_void_p(x.XOpenDisplay(display.encode()))
    check(d.value, 'XOpenDisplay')
    codes = [x.XKeysymToKeycode(d, k) & 255 for k in (0xffe3, 0xffe1, 0xffc7)]
    check(all(codes), 'X11 key map')
    try:
        for code in codes:
            xt.XTestFakeKeyEvent(d, code, 1, 0)
    finally:
        for code in reversed(codes):
            xt.XTestFakeKeyEvent(d, code, 0, 0)
        x.XSync(d, 0)
        x.XCloseDisplay(d)


def exercise(root, library, log):
    path = root / 'Config' / 'Manager.local.json'
    path.parent.mkdir()
    config = dict(desktop=dict(library=str(library), probeMode='off'),
                  emergencyStop=dict(enabled=True, hotkey='Ctrl+F10'), sounds=dict(enabled=False))
    path.write_text(json.dumps(config))
    c = Client(root)
    os.environ.pop('CUAMUX_X11_LAB')
    try:
        check(c.send('start')['code'] == 'LINUX_DESKTOP_UNSUPPORTED', 'Opt-in required')
    finally:
        os.environ['CUAMUX_X11_LAB']='1'
    check(c.send('start')['code'] == 'X11_HOTKEY_REQUIRED', 'Rejected lab binding')
    config['emergencyStop']['hotkey'] = 'Ctrl+Shift+F10'
    path.write_text(json.dumps(config))
    send(c, 'start', gui='off')
    check(any(w['title'] == TITLE for w in send(c, 'windows')), 'Driver list')
    state = send(c, 'status')
    check(not state['simulated'] and state['driverReady'] and state['emergencyStop']['hookReady'], 'Readiness')
    print('PASS Linux Manager, X11 worker, real Driver, hotkey')
    session = send(c, 'acquire', target=TITLE)['session']

    def run(action, **options):
        return send(c, 'run', session=session, steps=[dict(action=action, **options)])

    def hits():
        return log.read_text().splitlines().count('CLICK')

    shot = c.send('run', session=session, steps=[dict(action='capture', region=[20, 20, 200, 70],
                                                    maxDimension=100, format='jpeg', quality=85)])
    check(shot['ok'] and base64.b64decode(shot['base64']).startswith(b'\xff\xd8'), 'JPEG capture')
    frame = shot['data']['frame']
    check(shot['data']['frameActionable'] and (frame['width'], frame['height']) == (100, 35), 'Frame geometry')
    run('click', frame=frame['id'], x=50, y=17)
    wait(lambda: hits() == 1, 'Cropped screenshot target')
    tree = send(c, 'tree', session=session)['tree']
    button = next(n for n in tree['nodes'] if n['name'] == 'Test Counter')
    run('click', snapshot=tree['snapshotId'], element=button['id'])
    wait(lambda: hits() == 2, 'AT-SPI click')
    tree = send(c, 'tree', session=session)['tree']
    edit = next(n for n in tree['nodes'] if n['role'] == 'text')
    run('setValue', snapshot=tree['snapshotId'], element=edit['id'], text='verified')
    wait(lambda: 'value-ok' in log.read_text(), 'AT-SPI field')
    print('PASS crop, JPEG, scaled click, AT-SPI tree, click and value readback')
    run('move', x=110, y=210)
    run('resize', width=545, height=375)
    shot = c.send('shot', session=session)
    check(shot['ok'] and base64.b64decode(shot['base64']).startswith(b'\x89PNG'), 'PNG capture')
    bounds = shot['data']['frame']['window']
    check([bounds[k] for k in ('x','y','width','height')] == [110,210,545,375], 'Geometry')
    run('waitFocus', intervalMs=50)
    run('waitStable', intervalMs=80, samples=2, region=[260, 20, 42, 42])
    run('movePointer', foreground=True, space='client', x=100, y=214)
    run('waitPointerInside', intervalMs=50)
    run('press', foreground=True, key='F8')
    wait(lambda: 'F8-up' in log.read_text(), 'Key release')
    check(log.read_text().splitlines().count('F8-down') == 1, 'Key press')
    print('PASS focus, stable region, pointer position, observed F8 down and up')
    run('scroll', foreground=True, space='window', x=100, y=214, direction='down', amount=2)
    run('drag', foreground=True, space='client', x=85, y=235, toX=255, toY=235, durationMs=320)
    wait(lambda: 'button-release 235 55' in log.read_text(), 'Drag')
    check('button-press 65 55' in log.read_text() and 'scroll 80 34' in log.read_text(), 'Actual events')
    print('PASS move, resize, PNG, foreground scroll and drag targets')
    for operation, expected in (('maximize', 'maximized'), ('restore', 'normal'),
                                ('minimize', 'minimized'), ('restore', 'normal')):
        outcome=run(operation)
        check(outcome['steps'][0]['effect']=='verified', f"Unverified state after {operation}")
        wait(lambda: any(w['title']==TITLE and w['details']['state']==expected for w in send(c,'windows')), operation)
    print('PASS maximize, minimize and restore via Xfwm4')
    refusal = c.send('run', session=session, steps=[
        dict(action='click',space='window',x=105,y=55),
        dict(action='press', key='F10', modifiers=['ctrl','shift'], foreground=True)])
    check(refusal['code'] == 'EMERGENCY_KEY_RESERVED' and hits()==2, 'Stop chord preflight')
    for code in ('f10', 'F_10', 'f010'):
        denied=c.send('run',session=session,steps=[dict(action='press',key=code)])
        check(denied.get('code')=='EMERGENCY_KEY_RESERVED', 'Unmodified trigger should also be reserved')
    send(c,'gui',target='show')
    def panel_ready():
        panel=send(c,'gui',target='status')
        check(not panel['exhausted'], 'Qt X11 panel unavailable')
        return panel['running'] and panel['visible']
    wait(panel_ready, 'Qt X11 panel startup')
    panel=send(c,'gui',target='status')
    windows=send(c,'windows')
    check(any(w['title']==TITLE for w in windows) and
          all(w['details']['pid']!=panel['pid'] for w in windows), 'Panel must not be an automation target')
    print('PASS real Qt panel and GTK target coexist, Manager excludes its own panel')
    observer=Client(root,name='Lab observer')
    with ThreadPoolExecutor(max_workers=1) as pool:
        job=pool.submit(c.send,'run',session=session,steps=[
            dict(action='wait',delayMs=4500),
            dict(action='click',space='window',x=105,y=55)])
        wait(lambda: send(observer,'status')['active']>0, 'Pending click did not enter execution')
        trigger(os.environ['DISPLAY'])
        wait(lambda: send(observer,'status')['stopped'], 'Synthetic lab stop')
        check(not job.result(timeout=7)['ok'] and hits()==2, 'Pending click was not interrupted')
    denied = c.send('run', session=session, steps=[dict(action='click',space='window',x=105,y=55)])
    check(not denied['ok'] and hits()==2, 'Input after stop')
    print('PASS batch preflight and trigger aliases, XTest stop cancels pending click and blocks new input')
    send(c, 'stop', now=True)


def isolated(library):
    with tempfile.TemporaryDirectory(dir=ROOT/'Results/Linux',prefix='X11-') as path:
        root=Path(path)
        children=[]
        for name in PROGRAMS:
            shutil.copytree(image(ROOT,name).parent,image(root,name).parent)
        log=root/'events.txt'
        try:
            children.append(subprocess.Popen(['xfwm4','--compositor=off']))
            wait(lambda: '# 0x' in subprocess.getoutput('xprop -root _NET_SUPPORTING_WM_CHECK'), 'Xfwm4')
            with log.open('w') as output:
                children.append(subprocess.Popen([sys.executable,'-Bu',__file__,'--target'],stdout=output))
            wait(lambda: 'ready' in log.read_text(), 'GTK counter')
            exercise(root,library,log)
        finally:
            for p in reversed(children):
                if p.poll() is None:
                    p.terminate()
                    p.wait(timeout=4)
            paths={str(image(root,n)) for n in PROGRAMS}
            for proc in Path('/proc').glob('[0-9]*/exe'):
                try:
                    if os.readlink(proc) in paths:
                        fd=os.pidfd_open(int(proc.parent.name))
                        try:
                            if os.readlink(proc) in paths:
                                signal.pidfd_send_signal(fd,signal.SIGTERM)
                        finally:
                            os.close(fd)
                except (OSError, ProcessLookupError):
                    pass


def session_config(directory):
    # Only activate the services needed by the test desktop. In particular, do
    # not mount a document portal in a throwaway XDG_RUNTIME_DIR.
    services=Path(directory)/'services'
    services.mkdir()
    for name in ('org.a11y.Bus.service','org.xfce.Xfconf.service'):
        source=Path('/usr/share/dbus-1/services')/name
        check(source.is_file(), 'Missing D-Bus service '+name)
        (services/name).symlink_to(source)
    from xml.sax.saxutils import escape
    config=services.parent/'session.conf'
    config.write_text(f'''<busconfig>
      <type>session</type><auth>EXTERNAL</auth>
      <listen>unix:tmpdir=/tmp</listen>
      <servicedir>{escape(str(services))}</servicedir>
      <policy context="default">
        <allow user="{os.getuid()}"/>
        <allow send_destination="*"/><allow receive_sender="*"/><allow own="*"/>
      </policy>
    </busconfig>''')
    return str(config)


def main():
    if sys.argv[1:]==['--target']:
        return target()
    parser=argparse.ArgumentParser()
    parser.add_argument('library',type=Path)
    parser.add_argument('--child',action='store_true')
    args=parser.parse_args()
    check(os.getuid()!=0, 'Use a normal user')
    os.umask(0o077)
    if args.child:
        check(os.environ.get('CUAMUX_X11_LAB')=='1' and os.environ['DISPLAY'][1:].isdigit(), 'Private lab missing')
        verify_display(os.environ['DISPLAY'])
        return isolated(args.library.resolve(strict=True))
    with tempfile.TemporaryDirectory(prefix='CuaMux-Xvfb-') as tmp:
        env=os.environ.copy()
        for k in ('DISPLAY','WAYLAND_DISPLAY','SESSION_MANAGER','DBUS_SESSION_BUS_ADDRESS',
                  'AT_SPI_BUS_ADDRESS','XAUTHORITY','XDG_CONFIG_HOME','XDG_CACHE_HOME','XDG_DATA_HOME'):
            env.pop(k,None)
        env.update(HOME=tmp,XDG_RUNTIME_DIR=tmp,XDG_SESSION_TYPE='x11',XDG_CURRENT_DESKTOP='XFCE',
                   NO_AT_BRIDGE='0',CUAMUX_X11_LAB='1',GSETTINGS_BACKEND='memory',GIO_USE_VFS='local',
                   GDK_BACKEND='x11',QT_QPA_PLATFORM='xcb',LIBGL_ALWAYS_SOFTWARE='1')
        subprocess.run(['xvfb-run','-a','-s','-screen 0 1280x800x24 -nolisten tcp -noreset',
                        'dbus-run-session','--config-file='+session_config(tmp),'--',sys.executable,'-Bu',__file__,'--child',str(args.library.resolve(strict=True))],
                       env=env,check=True)


if __name__=='__main__':
    main()
