import { methods } from "./compatibility.ts";
import { obj, str, assert, type Obj, type Target } from "../core.ts";
import type { Win } from "../wait.ts";
import { windowRef, delivery, type Rpc } from "./types.ts";

export function describe(w: Obj): Win {
  const b = obj(w.bounds),
    a = obj(w.app),
    ref = obj(w.ref);
  return {
    pid: Number(a.pid),
    app: String(a.name ?? ""),
    id: str(ref.id),
    epoch: String(ref.epoch ?? 0),
    title: String(w.title ?? ""),
    bounds: {
      x: Number(b.x ?? 0),
      y: Number(b.y ?? 0),
      width: Number(b.width ?? 0),
      height: Number(b.height ?? 0),
    },
    focused: !!w.focused,
    onScreen: !!w.onScreen,
    state: String(w.state ?? ""),
    z: Number(w.zOrder ?? 0),
    display: String(w.displayId ?? ""),
  };
}

export async function listWindows(rpc: Rpc, timeout: number) {
  const { windows = [] } = await rpc(methods.list, {}, timeout);
  assert(Array.isArray(windows), "BAD_WINDOWS");
  return windows
    .map(obj)
    .filter((x) => x.ref && x.app && x.bounds)
    .map(describe);
}
export function activateWindow(rpc: Rpc, t: Target, timeout: number) {
  return rpc(methods.activate, { window: windowRef(t) }, timeout);
}
export function launchApp(rpc: Rpc, executable: string, timeout: number) {
  assert(timeout > 0, "TIMEOUT");
  return rpc(
    methods.launch,
    { app: { executable }, delivery: delivery(true) },
    timeout,
  );
}
