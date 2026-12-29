// Test-only reader. The normal cm_open() still rejects Xorg. Only export
// the checks below, never the window management or pointer entry points.
#include "../../Source/Platforms/Linux/CuaMux.Platform.Linux/X11.c"
#include <systemd/sd-login.h>
#define EXPORT __attribute__((visibility("default")))

static int local_session(pid_t peer) {
    const char *name=getenv("XDG_SESSION_ID");
    char *session=NULL,*type=NULL,*seat=NULL;
    uid_t uid;
    int ok=name && getuid()!=0 && !sd_pid_get_session(peer,&session) && !strcmp(name,session) &&
        !sd_session_get_uid(name,&uid) && uid==getuid() &&
        !sd_session_get_type(name,&type) && !strcmp(type,"x11") &&
        !sd_session_get_seat(name,&seat) && !strcmp(seat,"seat0") &&
        sd_session_is_remote(name)==0 && sd_session_is_active(name)==1;
    free(session);free(type);free(seat);
    return ok;
}

EXPORT display_t *seat_open(void) {
    int index=0;
    xcb_connection_t *c=xcb_connect(NULL,&index);
    struct ucred peer;
    socklen_t size=sizeof peer;
    char path[96],exe[256];
    if(!c || index || xcb_connection_has_error(c) ||
       getsockopt(xcb_get_file_descriptor(c),SOL_SOCKET,SO_PEERCRED,&peer,&size) ||
       peer.uid!=getuid() || !local_session(peer.pid)) goto fail;
    snprintf(path,sizeof path,"/proc/%d/exe",peer.pid);
    ssize_t n=readlink(path,exe,sizeof exe-1);
    if(n<0) goto fail;
    exe[n]=0;
    if(strcmp(exe,"/usr/lib/xorg/Xorg")) goto fail;
    xcb_screen_iterator_t it=xcb_setup_roots_iterator(xcb_get_setup(c));
    if(!it.rem) goto fail;
    display_t *d=calloc(1,sizeof *d);
    if(!d) goto fail;
    d->c=c; d->root=it.data->root;
    d->pid=atom(c,"_NET_WM_PID");
    d->active=atom(c,"_NET_ACTIVE_WINDOW");
    d->state=atom(c,"_NET_WM_STATE"); d->hidden=atom(c,"_NET_WM_STATE_HIDDEN");
    d->title=atom(c,"_NET_WM_NAME"); d->utf8=atom(c,"UTF8_STRING");
    return d;
fail:
    if(c) xcb_disconnect(c);
    return NULL;
}

EXPORT int seat_private_guard(void) {
    display_t *unexpected=cm_open();
    if(!unexpected) return 1;
    cm_close(unexpected);
    return 0;
}

EXPORT int seat_target(display_t *d,uint32_t w,int pid) {
    geometry_t g={0};
    char name[64];
    if(!cm_read(d,w,&g,name,sizeof name) || g.pid!=pid || g.width<100 || g.height<50 ||
        g.hidden || strcmp(name,"CuaMux Xorg Check")) return 0;
    return g.active?2:1;
}

EXPORT void seat_close(display_t *d) { cm_close(d); }
EXPORT int seat_grab(display_t *d) { return cm_grab(d); }
EXPORT int seat_poll(display_t *d) {
    int rc=cm_poll(d);
    if(rc) return rc;
    return d->held?2:0;
}
