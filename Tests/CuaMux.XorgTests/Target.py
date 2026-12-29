"""Temporary GTK fixture. Only reports its XID and whether F10 reached the widget."""
import sys
import gi
gi.require_version('Gtk','3.0')
gi.require_version('Gdk','3.0')
gi.require_version('GdkX11','3.0')
from gi.repository import Gtk, Gdk, GdkX11, GLib

w=Gtk.Window(title='CuaMux Xorg Check')
w.set_default_size(480,190)
w.set_position(Gtk.WindowPosition.CENTER)
box=Gtk.Box(orientation=Gtk.Orientation.VERTICAL,spacing=18,margin=24)
button=Gtk.Button(label='CuaMux Xorg Counter')
box.add(button)
hint=Gtk.Label(label='正在核对窗口和控件，请先不要按键。')
box.add(hint)
w.add(box)
w.connect('destroy',lambda *_: Gtk.main_quit())
w.connect('key-press-event',lambda _,e: print('F10',flush=True) if e.keyval==Gdk.KEY_F10 else False)

def command(*_):
    if sys.stdin.readline().strip()!='ready':
        Gtk.main_quit()
        return False
    hint.set_text('请按一次 Ctrl + Shift + F10，然后松开。')
    return True

GLib.io_add_watch(sys.stdin,GLib.IO_IN|GLib.IO_HUP,command)
GLib.timeout_add_seconds(165,lambda: Gtk.main_quit() or False)
w.show_all()
print(GdkX11.X11Window.get_xid(w.get_window()),flush=True)
Gtk.main()
