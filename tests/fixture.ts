import type { Obj, Session } from "../src/core.ts";
import { Desktop, describe } from "../src/desktop.ts";
import type { NativeWindows } from "../src/wait.ts";

export const defaults = {
  owner: "a".repeat(64),
  context: "default",
  quality: 80,
  maxDimension: 800,
};

export function deferred() {
  let resolve!: () => void, reject!: (reason: unknown) => void;
  const promise = new Promise<void>((yes, no) => {
    resolve = yes;
    reject = no;
  });
  return { promise, resolve, reject };
}

export function setup(native?: NativeWindows) {
  const stats = { lists: 0 };
  const win = {
    ref: { id: "abcdef", epoch: "2" },
    app: { pid: 12, name: "Test.exe" },
    title: "Demo",
    focused: true,
    onScreen: true,
    state: "WINDOW_STATE_NORMAL",
    bounds: { x: -100, y: 30, width: 800, height: 600 },
  };
  const calls: { method: string; args: Obj }[] = [];
  const d = new Desktop(async (method, args): Promise<Obj> => {
    if (method.endsWith("ListWindows")) {
      stats.lists++;
      return { windows: [win] };
    }
    calls.push({ method, args });
    if (method.endsWith("/Screenshot"))
      return {
        format: "IMAGE_FORMAT_JPEG",
        image: "ZmFrZQ==",
        imageSize: { width: 100, height: 50 },
      };
    if ((args.press as { repeat?: number })?.repeat === 4) throw Error("fault");
    return { report: { delivery: (args.target as Obj)?.delivery } };
  }, native);
  const s: Session = {
    id: "s",
    leases: new Map(),
    ...defaults,
    target: d.bind([describe(win)], { target: "test" }),
  };
  return {
    win,
    calls,
    d,
    stats,
    run: (q: Obj) => d.execute(s, q, Date.now() + 5000),
    s,
  };
}
