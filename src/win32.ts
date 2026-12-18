import { processLevel } from "./win32-integrity.ts";
import koffi from "koffi";
import { setTimeout as delay } from "node:timers/promises";
import { Fault, assert, int, type Obj, type Rect } from "./core.ts";
import {
  sameBounds,
  type Win,
  type NativeWindows,
  type NativeSubmit,
  type NativeWindow,
  type WindowState,
} from "./wait.ts";

// These are local opaque handles. No HWND crosses the IPC boundary.
const u = koffi.load("user32.dll");
const k = koffi.load("kernel32.dll");
const dwm = koffi.load("dwmapi.dll");
koffi.struct("TcmPoint", { x: "int32", y: "int32" });
koffi.struct("TcmRect", {
  left: "int32",
  top: "int32",
  right: "int32",
  bottom: "int32",
});
koffi.proto("int __stdcall TcmEnumProc(uintptr_t, intptr_t)");
const enumerate = u.func("int __stdcall EnumWindows(TcmEnumProc *, intptr_t)");
const identity = u.func(
  "uint32 __stdcall GetWindowThreadProcessId(uintptr_t, _Out_ uint32 *)",
);
const text = u.func("int __stdcall GetWindowTextW(uintptr_t, void *, int)");
const className = u.func("int __stdcall GetClassNameW(uintptr_t, void *, int)");
const visible = u.func("int __stdcall IsWindowVisible(uintptr_t)");
const minimized = u.func("int __stdcall IsIconic(uintptr_t)");
const maximized = u.func("int __stdcall IsZoomed(uintptr_t)");
const foreground = u.func("uintptr_t __stdcall GetForegroundWindow()");
const rect = u.func("int __stdcall GetWindowRect(uintptr_t, _Out_ TcmRect *)");
const frame = dwm.func(
  "int __stdcall DwmGetWindowAttribute(uintptr_t, uint32, _Out_ TcmRect *, uint32)",
);
const clientRect = u.func(
  "int __stdcall GetClientRect(uintptr_t, _Out_ TcmRect *)",
);
const cursor = u.func("int __stdcall GetCursorPos(_Out_ TcmPoint *)");
const hit = u.func("uintptr_t __stdcall WindowFromPoint(TcmPoint)");
const ancestor = u.func("uintptr_t __stdcall GetAncestor(uintptr_t, uint32)");
const toClient = u.func(
  "int __stdcall ScreenToClient(uintptr_t, _Inout_ TcmPoint *)",
);
const dpi = u.func("intptr_t __stdcall SetThreadDpiAwarenessContext(intptr_t)");
const show = u.func("int __stdcall ShowWindowAsync(uintptr_t, int)");
const position = u.func(
  "int __stdcall SetWindowPos(uintptr_t, uintptr_t, int, int, int, int, uint32)",
);
const post = u.func(
  "int __stdcall PostMessageW(uintptr_t, uint32, uintptr_t, intptr_t)",
);
const lastError = k.func("uint32 __stdcall GetLastError()");
const clearError = k.func("void __stdcall SetLastError(uint32)");

type Edges = { left: number; right: number; top: number; bottom: number };
function physical<T>(fn: () => T) {
  const old = dpi(-4); // per-monitor V2. Never hold this context over await.
  assert(old, "NATIVE_DPI_UNAVAILABLE");
  try {
    return fn();
  } finally {
    dpi(old);
  }
}
function bounds(hwnd: number, extended = false): Rect | undefined {
  const b = {} as Edges;
  if (extended ? frame(hwnd, 9, b, 16) !== 0 : !rect(hwnd, b)) return;
  return {
    x: b.left,
    y: b.top,
    width: b.right - b.left,
    height: b.bottom - b.top,
  };
}
function title(h: number, cls = false) {
  const buf = Buffer.alloc(cls ? 512 : 65536);
  const n = (cls ? className : text)(h, buf, buf.length / 2);
  return buf.toString("utf16le", 0, n * 2);
}
function thread(h: number, pid: number) {
  const out = [0];
  const tid = identity(h, out);
  return out[0] === pid ? tid : 0;
}
function inside(h: number) {
  const p = { x: 0, y: 0 },
    b = {} as Edges;
  if (!cursor(p)) return null;
  const leaf = hit(p);
  if (!leaf || ancestor(leaf, 2) !== h) return false; // GA_ROOT, not owner of a popup
  if (!toClient(h, p) || !clientRect(h, b)) return null;
  return p.x >= b.left && p.y >= b.top && p.x < b.right && p.y < b.bottom;
}

// Resolve the opaque TC reference once, accepting either TC frame convention.
function matches(h: number, w: Win) {
  if (!visible(h) || thread(h, w.pid) === 0 || title(h) !== w.title)
    return false;
  return [false, true].some((ext) => {
    const r = bounds(h, ext);
    return r && sameBounds(r, w.bounds);
  });
}
function bind(w: Win, submit?: NativeSubmit): NativeWindow | undefined {
  const candidates: number[] = [];
  if (!w.pid || w.pid === process.pid) return;
  if (
    !enumerate((h: number) => {
      if (matches(h, w)) candidates.push(h);
      return 1;
    }, 0) ||
    candidates.length !== 1
  )
    return;
  const h = candidates[0],
    tid = thread(h, w.pid),
    cls = title(h, true);
  if (!tid || !cls) return;
  const created = processLevel(w.pid).created;
  const identity = created
    ? JSON.stringify([String(h), w.pid, created, tid, cls])
    : undefined;
  const alive = () =>
    thread(h, w.pid) === tid &&
    title(h, true) === cls &&
    (!created || processLevel(w.pid).created === created);
  let extended = false;
  function verify(fresh: Win) {
    return physical(() => {
      assert(alive(), "TARGET_GONE");
      if (!matches(h, fresh)) return false;
      const b = bounds(h);
      extended = !!b && !sameBounds(b, fresh.bounds);
      return true;
    });
  }
  function read(): WindowState {
    return physical(() => {
      assert(alive(), "TARGET_GONE");
      const mini = !!minimized(h);
      const b = bounds(h, extended) ?? bounds(h);
      assert(b, "NATIVE_HANDLE_UNAVAILABLE");
      return {
        focused: foreground() === h,
        onScreen: !!visible(h) && !mini,
        state: mini
          ? "WINDOW_STATE_MINIMIZED"
          : maximized(h)
            ? "WINDOW_STATE_MAXIMIZED"
            : "WINDOW_STATE_NORMAL",
        pointerInside: mini ? false : inside(h),
        bounds: b,
      };
    });
  }
  async function change(action: string, q: Obj, end: number) {
    const details = { backend: "win32", action };
    const wasMinimized = !!minimized(h);
    let done: (b: Rect) => boolean;
    let send: () => number;
    let a = 0,
      b = 0;
    if (action === "close") {
      assert(q.confirm === true, "CONFIRM_REQUIRED");
      send = () => post(h, 0x10, 0, 0); // WM_CLOSE
      done = () => false;
    } else if (action === "resize" || action === "move-window") {
      assert(!wasMinimized && !maximized(h), "NORMAL_WINDOW_REQUIRED");
      const flags = 0x4000 | 0x10 | 4; // ASYNCWINDOWPOS | NOACTIVATE | NOZORDER
      if (action === "resize") {
        const width = int(q.width, 1, 16384),
          height = int(q.height, 1, 16384);
        a = width;
        b = height;
        send = () => position(h, 0, 0, 0, width, height, flags | 2);
        done = (b) => b.width === width && b.height === height;
      } else {
        const x = int(q.x, -32000, 32000),
          y = int(q.y, -32000, 32000);
        a = x;
        b = y;
        send = () => position(h, 0, x, y, 0, 0, flags | 1);
        done = (b) => b.x === x && b.y === y;
      }
    } else {
      const cmd = (
        { minimize: 6, maximize: 3, restore: 9 } as Record<string, number>
      )[action];
      assert(cmd, "UNSUPPORTED");
      send = () => show(h, cmd);
      done = () =>
        action === "minimize"
          ? !!minimized(h)
          : !minimized(h) &&
            (action === "maximize"
              ? !!maximized(h)
              : wasMinimized || !maximized(h));
    }

    return verifyChange();
    async function verifyChange() {
      physical(() => {
        assert(alive(), "TARGET_GONE");
        assert(Date.now() < end, "TIMEOUT");
        if (submit) return;
        clearError(0);
        if (!send()) {
          const error = lastError();
          throw new Fault(
            error === 5 ? "NATIVE_ACCESS_DENIED" : "WINDOW_ACTION_FAILED",
            { ...details, error, dispatched: false },
          );
        }
      });
      if (submit) {
        assert(identity, "WINDOW_IDENTITY_UNKNOWN");
        await submit(identity, action, a, b, end);
      }
      const sent = { ...details, dispatched: true };
      const until = Math.min(end, Date.now() + 3000);
      let observed: Rect | undefined;
      for (;;) {
        if (!alive()) {
          if (action === "close") return { ...sent, verified: true };
          throw new Fault("TARGET_GONE", sent);
        }
        observed = physical(() => bounds(h));
        if (observed && done(observed))
          return { ...sent, verified: true, outerBounds: observed };
        if (Date.now() >= until)
          throw new Fault("WINDOW_STATE_TIMEOUT", {
            ...sent,
            verified: false,
            outerBounds: observed,
          });
        await delay(Math.min(75, until - Date.now()));
      }
    }
  }
  return verify(w)
    ? { className: cls, identity, verify, read, change }
    : undefined;
}
export const win32: NativeWindows = {
  foregroundPid() {
    const pid = [0];
    identity(foreground(), pid);
    return pid[0]!;
  },
  processLevel,
  bind: (w, submit) => physical(() => bind(w, submit)),
};
