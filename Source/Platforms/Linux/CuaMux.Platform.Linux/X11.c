// The lab owns a private Xvfb. Never install grabs on the user's seat.
// Keep native XCB layouts and allocation ownership on this side of the boundary.
#define _GNU_SOURCE
#include <xcb/xcb.h>
#include <xcb/res.h>
#include <xcb/xcb_keysyms.h>
#include <X11/keysym.h>
#include <sys/socket.h>
#include <unistd.h>
#include <stdint.h>
#include <string.h>
#include <stdlib.h>
#include <stdio.h>

typedef struct {
    xcb_connection_t *c;
    xcb_window_t root;
    xcb_atom_t pid, title, utf8, state, hidden, hmax, vmax, active, close, change;
    xcb_keycode_t trigger;
    int held;
} display_t;

typedef struct {
    int pid, x, y, width, height, active, inside, hidden, maximized;
} geometry_t;

static xcb_atom_t atom(xcb_connection_t *c, const char *name) {
    xcb_intern_atom_reply_t *r=xcb_intern_atom_reply(c,xcb_intern_atom(c,0,strlen(name),name),NULL);
    xcb_atom_t a=r ? r->atom : XCB_NONE;
    free(r);
    return a;
}

void cm_close(display_t *d) {
    if (d) { xcb_disconnect(d->c); free(d); }
}

display_t *cm_open(void) {
    int index=0;
    xcb_connection_t *c=xcb_connect(NULL,&index);
    struct ucred creds;
    socklen_t len=sizeof creds;
    char file[96], peer[256];
    if (!c || xcb_connection_has_error(c) || index!=0 ||
        getsockopt(xcb_get_file_descriptor(c),SOL_SOCKET,SO_PEERCRED,&creds,&len) ||
        creds.uid!=getuid()) goto fail;
    snprintf(file,sizeof file,"/proc/%d/exe",creds.pid);
    ssize_t n=readlink(file,peer,sizeof peer-1);
    if(n<0) goto fail;
    peer[n]=0;
    if(strcmp(peer,"/usr/bin/Xvfb")) goto fail;
    xcb_screen_iterator_t it=xcb_setup_roots_iterator(xcb_get_setup(c));
    if(!it.rem) goto fail;
    display_t *d=calloc(1,sizeof *d);
    if(!d) goto fail;
    d->c=c; d->root=it.data->root;
    d->pid=atom(c,"_NET_WM_PID"); d->title=atom(c,"_NET_WM_NAME");
    d->utf8=atom(c,"UTF8_STRING"); d->state=atom(c,"_NET_WM_STATE");
    d->hidden=atom(c,"_NET_WM_STATE_HIDDEN"); d->hmax=atom(c,"_NET_WM_STATE_MAXIMIZED_HORZ");
    d->vmax=atom(c,"_NET_WM_STATE_MAXIMIZED_VERT"); d->active=atom(c,"_NET_ACTIVE_WINDOW");
    d->close=atom(c,"_NET_CLOSE_WINDOW"); d->change=atom(c,"WM_CHANGE_STATE");
    if(xcb_connection_has_error(c)) {cm_close(d);return NULL;}
    return d;
fail:
    if(c) xcb_disconnect(c);
    return NULL;
}

int cm_alive(display_t *d) { return !xcb_connection_has_error(d->c); }

static int property(display_t *d,xcb_window_t w,xcb_atom_t name,xcb_atom_t type,void *out,int cap) {
    xcb_get_property_reply_t *r=xcb_get_property_reply(d->c,
        xcb_get_property(d->c,0,w,name,type,0,(cap+3)/4),NULL);
    if(!r) return 0;
    int size=r->type==type ? xcb_get_property_value_length(r):0;
    if(size>cap) size=cap;
    if(size) memcpy(out,xcb_get_property_value(r),size);
    free(r);
    return size;
}

// Cross-check the client-supplied PID with the server's local X-Resource identity.
static int owner(display_t *d,xcb_window_t w) {
    uint32_t pid=0;
    if(!w || property(d,w,d->pid,XCB_ATOM_CARDINAL,&pid,4)!=4 || pid<=1) return 0;
    xcb_res_client_id_spec_t spec={w,XCB_RES_CLIENT_ID_MASK_LOCAL_CLIENT_PID};
    xcb_res_query_client_ids_reply_t *r=xcb_res_query_client_ids_reply(d->c,
        xcb_res_query_client_ids(d->c,1,&spec),NULL);
    if(!r) return 0;
    int same=0;
    xcb_res_client_id_value_iterator_t i=xcb_res_query_client_ids_ids_iterator(r);
    for(;i.rem;xcb_res_client_id_value_next(&i))
        if(i.data->spec.mask==spec.mask && xcb_res_client_id_value_value_length(i.data)==1 &&
           *xcb_res_client_id_value_value(i.data)==pid) same=1;
    free(r);
    return same?(int)pid:0;
}

static xcb_window_t active(display_t *d) {
    xcb_window_t w=0;
    property(d,d->root,d->active,XCB_ATOM_WINDOW,&w,4);
    return w;
}
int cm_foreground(display_t *d) { return owner(d,active(d)); }

static int contains_window(display_t *d,xcb_window_t w,xcb_window_t ancestor) {
    for(int i=0;i<32 && w && w!=d->root;i++) {
        if(w==ancestor) return 1;
        xcb_query_tree_reply_t *r=xcb_query_tree_reply(d->c,xcb_query_tree(d->c,w),NULL);
        if(!r) break;
        w=r->parent;free(r);
    }
    return 0;
}
int cm_hit(display_t *d,xcb_window_t w,int x,int y) {
    if(x<0 || y<0 || x>32767 || y>32767) return 0;
    xcb_window_t cur=d->root;
    for(int i=0;i<32;i++) {
        xcb_translate_coordinates_reply_t *r=xcb_translate_coordinates_reply(d->c,
            xcb_translate_coordinates(d->c,d->root,cur,x,y),NULL);
        if(!r) return 0;
        cur=r->child;free(r);
        if(cur==w) return 1;
        if(!cur) break;
    }
    return 0;
}
int cm_read(display_t *d,xcb_window_t w,geometry_t *g,char *title,int cap) {
    uint32_t watch=XCB_EVENT_MASK_STRUCTURE_NOTIFY;
    xcb_generic_error_t *error=xcb_request_check(d->c,
        xcb_change_window_attributes_checked(d->c,w,XCB_CW_EVENT_MASK,&watch));
    if(error) {free(error);return 0;}
    g->pid=owner(d,w);
    if(!g->pid) return 0;
    xcb_get_geometry_reply_t *r=xcb_get_geometry_reply(d->c,xcb_get_geometry(d->c,w),NULL);
    if(!r) return 0;
    g->width=r->width;g->height=r->height;free(r);
    xcb_translate_coordinates_reply_t *t=xcb_translate_coordinates_reply(d->c,
        xcb_translate_coordinates(d->c,w,d->root,0,0),NULL);
    if(!t) return 0;
    g->x=t->dst_x;g->y=t->dst_y;free(t);
    xcb_get_input_focus_reply_t *focus=xcb_get_input_focus_reply(d->c,xcb_get_input_focus(d->c),NULL);
    g->active=focus && active(d)==w && contains_window(d,focus->focus,w);
    free(focus);
    xcb_query_pointer_reply_t *p=xcb_query_pointer_reply(d->c,xcb_query_pointer(d->c,w),NULL);
    g->inside=p && p->same_screen && p->win_x>=0 && p->win_x<g->width &&
        p->win_y>=0 && p->win_y<g->height && cm_hit(d,w,p->root_x,p->root_y);
    free(p);
    xcb_atom_t states[64]; int m=0;
    int count=property(d,w,d->state,XCB_ATOM_ATOM,states,sizeof states)/4;
    g->hidden=0;
    for(int i=0;i<count;i++) {
        if(states[i]==d->hidden) g->hidden=1;
        if(states[i]==d->hmax) m|=1;
        if(states[i]==d->vmax) m|=2;
    }
    g->maximized=m==3;
    int size=property(d,w,d->title,d->utf8,title,cap-1);
    if(!size) size=property(d,w,XCB_ATOM_WM_NAME,XCB_ATOM_STRING,title,cap-1);
    title[size]=0;
    return cm_alive(d);
}

uint32_t cm_destroyed(display_t *d) {
    xcb_generic_event_t *e;
    while((e=xcb_poll_for_event(d->c))) {
        uint32_t w=(e->response_type==XCB_DESTROY_NOTIFY) ? ((xcb_destroy_notify_event_t*)e)->window:0;
        free(e);if(w) return w;
    }
    return 0;
}
int cm_post(display_t *d,xcb_window_t w,int kind) {
    xcb_client_message_event_t msg={.response_type=XCB_CLIENT_MESSAGE,.format=32,.window=w};
    if(kind==1) { msg.type=d->change;msg.data.data32[0]=3; }
    else if(kind==2 || kind==3) {
        if(kind==2) xcb_map_window(d->c,w);
        msg.type=d->state;msg.data.data32[0]=kind==3;
        msg.data.data32[1]=d->hmax;msg.data.data32[2]=d->vmax;msg.data.data32[3]=2;
    } else if(kind==4) {msg.type=d->close;msg.data.data32[1]=2;}
    else return 0;
    xcb_generic_error_t *err=xcb_request_check(d->c,xcb_send_event_checked(d->c,0,d->root,
        XCB_EVENT_MASK_SUBSTRUCTURE_REDIRECT|XCB_EVENT_MASK_SUBSTRUCTURE_NOTIFY,(const char *)&msg));
    if(err) {free(err);return 0;}
    return cm_alive(d);
}
int cm_pointer(display_t *d,int move,int x,int y) {
    if(move) xcb_warp_pointer(d->c,0,d->root,0,0,0,0,x,y);
    xcb_query_pointer_reply_t *r=xcb_query_pointer_reply(d->c,xcb_query_pointer(d->c,d->root),NULL);
    int ok=r && r->root_x==x && r->root_y==y;free(r);return ok;
}

// Dedicated connection. One consuming lab chord, never observe unrelated keystrokes.
int cm_grab(display_t *d) {
    xcb_key_symbols_t *syms=xcb_key_symbols_alloc(d->c);
    if(!syms) return 0;
    xcb_keycode_t *codes=xcb_key_symbols_get_keycode(syms,XK_F10);
    if(codes) {d->trigger=codes[0];free(codes);}
    xcb_key_symbols_free(syms);
    if(!d->trigger) return 0;
    for(int i=0;i<4;i++) {
        int mods=XCB_MOD_MASK_CONTROL|XCB_MOD_MASK_SHIFT|(i&1?XCB_MOD_MASK_LOCK:0)|(i&2?XCB_MOD_MASK_2:0);
        xcb_generic_error_t *e=xcb_request_check(d->c,xcb_grab_key_checked(d->c,0,d->root,
            mods,d->trigger,XCB_GRAB_MODE_ASYNC,XCB_GRAB_MODE_ASYNC));
        if(e) {free(e);return 0;}
    }
    return cm_alive(d);
}
int cm_poll(display_t *d) {
    xcb_generic_event_t *e;
    while((e=xcb_poll_for_event(d->c))) {
        int type=e->response_type&127;
        int match=(type==XCB_KEY_PRESS || type==XCB_KEY_RELEASE) && ((xcb_key_press_event_t*)e)->detail==d->trigger;
        free(e);
        if(match && type==XCB_KEY_RELEASE) d->held=0;
        if(match && type==XCB_KEY_PRESS && !d->held) {d->held=1;return 1;}
    }
    return cm_alive(d)?0:-1;
}
