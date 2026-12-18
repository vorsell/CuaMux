import { setTimeout as sleep } from "node:timers/promises";
import {
  Fault,
  assert,
  int,
  type Obj,
  type Rect,
  type Target,
} from "./core.ts";

export type Win = Target & {
  title: string;
  bounds: Rect;
  focused: boolean;
  onScreen: boolean;
  state: string;
  z: number;
  display: string;
  pointerInside?: boolean | null;
};
export type WindowState = Pick<
  Win,
  "focused" | "onScreen" | "state" | "pointerInside" | "bounds"
>;
export type NativeSubmit = (
  identity: string,
  verb: string,
  a: number,
  b: number,
  deadline: number,
) => Promise<void>;
export type NativeWindows = {
  foregroundPid?: () => number;
  processLevel?: import("./privilege.ts").ProcessReader;
  // The closure is private to a bound TC target. Never trust client-supplied HWNDs.
  bind(w: Win, submit?: NativeSubmit): NativeWindow | undefined;
};
export type NativeWindow = {
  readonly className?: string;
  readonly identity?: string; // Local only. Never sent to clients.
  read(): WindowState;
  verify(w: Win): boolean;
  change(action: string, q: Obj, end: number): Promise<Obj>;
};
export type WaitConfig = {
  waitSeconds: number;
  maxWaitSeconds: number;
  waitPollMs: number;
  waitStableMs: number;
};
export const defaults: WaitConfig = {
  waitSeconds: 10,
  maxWaitSeconds: 300,
  waitPollMs: 200,
  waitStableMs: 200,
};
export const standalone = ["wait-focus", "wait-window", "wait-pointer-inside"];
export function waiting(q: Obj) {
  return (
    standalone.includes(String(q.action)) ||
    q.waitForFocus === true ||
    q.waitForPointerInside === true
  );
}
export function validateWait(q: Obj, input: boolean) {
  for (const k of ["waitForFocus", "waitForPointerInside"])
    if (k in q) assert(typeof q[k] === "boolean", "BAD_FLAG");
  if (waiting(q) || q.waitTimeout !== undefined) {
    assert(
      (input || standalone.includes(String(q.action))) && waiting(q),
      "BAD_WAIT_ACTION",
    );
    if (q.interval !== undefined) int(q.interval, 100, 5000);
    if (q.waitTimeout !== undefined)
      int(q.waitTimeout, 1, Number.MAX_SAFE_INTEGER);
  }
}

function checkLimit(requestedSeconds: number, cfg: WaitConfig, step?: number) {
  if (requestedSeconds > cfg.maxWaitSeconds)
    throw new Fault("WAIT_LIMIT_EXCEEDED", {
      requestedSeconds,
      maxWaitSeconds: cfg.maxWaitSeconds,
      dispatched: false,
      ...(step === undefined ? {} : { step, completed: 0 }),
    });
  return requestedSeconds;
}

// Explicit values must be valid independently, even when another deadline
// would expire first. Only implicit defaults may be shortened.
export function waitSeconds(q: Obj, cfg: WaitConfig, step?: number) {
  const timeout =
    q.timeout === undefined
      ? undefined
      : checkLimit(int(q.timeout, 1, Number.MAX_SAFE_INTEGER), cfg, step);
  if (q.waitTimeout !== undefined)
    return checkLimit(
      int(q.waitTimeout, 1, Number.MAX_SAFE_INTEGER),
      cfg,
      step,
    );
  if (standalone.includes(String(q.action)) && timeout !== undefined)
    return timeout;
  return Math.min(cfg.waitSeconds, cfg.maxWaitSeconds);
}

export function fixedWaitMs(ms: unknown, cfg: WaitConfig, step?: number) {
  const value = int(ms, 0, Number.MAX_SAFE_INTEGER);
  checkLimit(value / 1000, cfg, step);
  return value;
}

export function stepWaitSeconds(q: Obj, cfg: WaitConfig, step?: number) {
  if (q.action === "wait") {
    if (q.timeout !== undefined)
      checkLimit(int(q.timeout, 1, Number.MAX_SAFE_INTEGER), cfg, step);
    return Math.ceil(fixedWaitMs(q.ms, cfg, step) / 1000);
  }
  if (waiting(q)) return waitSeconds(q, cfg, step);
  if (
    q.action === "wait-change" ||
    q.action === "wait-stable" ||
    (q.wait === true && (q.action === "acquire" || q.action === "target"))
  ) {
    if (q.timeout !== undefined)
      checkLimit(int(q.timeout, 1, Number.MAX_SAFE_INTEGER), cfg, step);
    return 0;
  }
}

export function requestSeconds(
  q: Obj,
  cfg: WaitConfig & { requestSeconds: number },
) {
  const batch = q.action === "run" && Array.isArray(q.steps);
  const steps = batch ? (q.steps as unknown[]) : [q];
  let hasWait = false,
    budget = cfg.requestSeconds;
  for (const [index, item] of steps.entries()) {
    if (!item || typeof item !== "object") continue;
    const seconds = stepWaitSeconds(
      item as Obj,
      cfg,
      batch ? index + 1 : undefined,
    );
    if (seconds === undefined) continue;
    hasWait = true;
    budget = Math.max(budget, seconds);
  }
  if (!hasWait)
    return int(q.timeout ?? cfg.requestSeconds, 1, cfg.requestSeconds);
  if (q.timeout !== undefined)
    return checkLimit(int(q.timeout, 1, Number.MAX_SAFE_INTEGER), cfg);
  return Math.min(cfg.maxWaitSeconds, budget);
}

export function visible(w: WindowState) {
  return (
    w.onScreen &&
    w.state !== "WINDOW_STATE_MINIMIZED" &&
    w.bounds.width > 0 &&
    w.bounds.height > 0
  );
}
export function sameBounds(a: Rect, b: Rect) {
  return (
    a.x === b.x && a.y === b.y && a.width === b.width && a.height === b.height
  );
}

// Poll read-only state. No callback in this function may dispatch input.
export async function awaitReady(
  q: Obj,
  end: number,
  cfg: WaitConfig,
  fresh: (until: number) => Promise<Win>,
  poll: (until: number) => Promise<WindowState>,
  signal?: AbortSignal,
) {
  const start = Date.now();
  const automatic = !standalone.includes(String(q.action));
  const until = Math.min(end, start + waitSeconds(q, cfg) * 1000);
  const interval = int(q.interval ?? cfg.waitPollMs, 100, 5000);
  const focus =
    q.action === "wait-focus" || q.waitForFocus || (automatic && q.foreground);
  const pointer = q.action === "wait-pointer-inside" || q.waitForPointerInside;
  let last: WindowState | undefined;
  let unmet: string[] = [];
  let stableSince: number | undefined;
  const expired = () =>
    new Fault("WAIT_TIMEOUT", {
      waitedMs: Date.now() - start,
      maxWaitSeconds: cfg.maxWaitSeconds,
      focused: last?.focused ?? null,
      pointerInside: last?.pointerInside ?? null,
      unmet,
      dispatched: false,
    });
  function check() {
    if (signal?.aborted)
      throw new Fault("CLIENT_DISCONNECTED", { dispatched: false });
    if (Date.now() >= until) throw expired();
  }
  function satisfied(w: WindowState) {
    last = w;
    unmet = [];
    if (!visible(w)) unmet.push("visible");
    if (focus && !w.focused) unmet.push("focus");
    if (pointer) {
      if (w.pointerInside == null)
        throw new Fault("NATIVE_HANDLE_UNAVAILABLE", { dispatched: false });
      if (!w.pointerInside) unmet.push("pointerInside");
    }
    return !unmet.length;
  }
  try {
    check();
    const initial = await fresh(until);
    check();
    if (satisfied(initial)) return initial;
    // Do not reinterpret a pending click against a restored/moved layout.
    if (automatic && !visible(initial))
      throw new Fault("WINDOW_NOT_VISIBLE", { dispatched: false });
    function ensureLayout(w: WindowState) {
      if (!automatic) return;
      if (
        !visible(w) ||
        !sameBounds(initial.bounds, w.bounds) ||
        initial.state !== w.state ||
        ("display" in w && initial.display !== w.display)
      )
        throw new Fault("WINDOW_CHANGED", { dispatched: false });
    }
    for (;;) {
      await sleep(Math.min(interval, Math.max(0, until - Date.now())));
      check();
      const sample = await poll(until);
      check();
      ensureLayout(sample);
      if (!satisfied(sample)) {
        stableSince = undefined;
        continue;
      }
      stableSince ??= Date.now();
      if (Date.now() - stableSince < cfg.waitStableMs) {
        unmet = ["stable"];
        continue;
      }
      // Never use a shared polling sample to authorize delivery.
      const final = await fresh(until);
      check();
      ensureLayout(final);
      if (satisfied(final)) return final;
      stableSince = undefined;
    }
  } catch (e) {
    if (
      e instanceof Fault &&
      ["RPC_TIMEOUT", "TIMEOUT"].includes(e.code) &&
      Date.now() >= until
    )
      throw expired();
    throw e;
  }
}
