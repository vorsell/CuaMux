import { windowInfo } from "./window-diagnostics.ts";
import { randomUUID } from "node:crypto";
import { setTimeout as delay } from "node:timers/promises";
import {
  assert,
  Fault,
  int,
  str,
  obj,
  Locks,
  type Obj,
  type Target,
  type Session,
} from "./core.ts";
import { Accessibility, type AccessibilityConfig } from "./accessibility.ts";
import { probeMode, type ProbeMode } from "./probe-manager.ts";
import { treeActions } from "./tree.ts";
import { geometry, rectangle, usable } from "./geometry.ts";
import { input, isElementInput, isInput, isKeyboard, plan } from "./input.ts";
import {
  awaitReady,
  fixedWaitMs,
  stepWaitSeconds,
  defaults,
  standalone,
  waiting,
  validateWait,
  type Win,
  type WaitConfig,
  type WindowState,
  type NativeWindow,
  type NativeWindows,
} from "./wait.ts";

export { point } from "./geometry.ts";
export { describe } from "./tc/windows.ts";
export type { Rpc } from "./tc/types.ts";
import { listWindows, activateWindow } from "./tc/windows.ts";
import { receipt, type Rpc, type PreparedInput } from "./tc/types.ts";
import { screenshot } from "./tc/computer.ts";

function remaining(end: number) {
  const ms = end - Date.now();
  assert(ms > 0, "TIMEOUT");
  return ms;
}
function select(ws: Win[], q: Obj) {
  const name = q.target === undefined ? "" : str(q.target).toLowerCase();
  if (q.pid !== undefined) int(q.pid, 1, 4294967295);
  if (q.windowId !== undefined) str(q.windowId);
  if (q.title !== undefined) str(q.title);
  return ws.filter(
    (w) =>
      (!name ||
        [w.app, w.app.replace(/\.exe$/i, ""), w.title].some(
          (v) => v.toLowerCase() === name,
        )) &&
      (q.pid === undefined || w.pid === q.pid) &&
      (q.windowId === undefined || w.id === q.windowId) &&
      (q.title === undefined || w.title === q.title),
  );
}
export function resolve(ws: Win[], q: Obj): Target {
  assert(q.target || q.pid || q.windowId || q.title, "NO_SELECTOR");
  const matches = select(ws, q);
  assert(matches.length, "WINDOW_NOT_FOUND");
  if (matches.length !== 1)
    throw new Fault(
      "WINDOW_AMBIGUOUS",
      matches.map((w) => ({ pid: w.pid, id: w.id, title: w.title })),
    );
  const { pid, app, id, epoch } = matches[0];
  return { pid, app, id, epoch };
}

export class Desktop {
  locks = new Locks();
  rpc: Rpc;
  readonly native?: NativeWindows;
  readonly cfg: WaitConfig;
  private handles = new WeakMap<Target, NativeWindow>();
  private shared?: Promise<Map<string, Win>>;

  readonly ax?: Accessibility;
  constructor(
    rpc: Rpc,
    native?: NativeWindows,
    cfg: WaitConfig & { accessibility?: AccessibilityConfig } = defaults,
  ) {
    if (cfg.accessibility)
      this.ax = new Accessibility(cfg.accessibility, (...args) =>
        this.rpc(...args),
      );
    this.rpc = rpc;
    this.native = native;
    this.cfg = cfg;
  }
  bind(ws: Win[], q: Obj) {
    const t = resolve(ws, q);
    const w = ws.find((v) => v.id === t.id)!;
    const handle = this.native?.bind(w);
    if (handle) this.handles.set(t, handle);
    return t;
  }
  private appKey(t: Target) {
    return JSON.stringify([
      t.app.toLowerCase() || t.id,
      this.handles.get(t)?.className ?? "",
    ]);
  }
  probeBound(t: Target, end: number, mode: ProbeMode = "auto") {
    return this.ax?.probe(t, this.appKey(t), end, mode, (read) =>
      this.locks.run(["window:" + t.id], read),
    );
  }
  private async poll(t: Target, end: number): Promise<WindowState> {
    const handle = this.handles.get(t);
    if (handle) return handle.read();
    // Coalesce concurrent fallback polls only, never a final validation.
    this.shared ??= this.windows(end)
      .then((ws) => new Map(ws.map((w) => [w.id, w])))
      .finally(() => {
        this.shared = undefined;
      });
    const w = (await this.shared).get(t.id);
    assert(
      w && w.pid === t.pid && w.app === t.app && w.epoch === t.epoch,
      "TARGET_GONE",
    );
    return w;
  }
  async windows(end: number, q: Obj = {}) {
    return select(await listWindows(this.rpc, remaining(end)), q);
  }
  async current(t: Target, end: number, diagnostic = false) {
    const w = (await this.windows(end)).find(
      (x) =>
        x.id === t.id &&
        x.pid === t.pid &&
        x.epoch === t.epoch &&
        x.app === t.app,
    );
    assert(w, "TARGET_GONE");
    return windowInfo(w, this.handles.get(t), diagnostic);
  }
  async capture(w: Win, s: Session, q: Obj, end: number) {
    usable(w);
    const rect = rectangle(q, w),
      format = str(q.format ?? "jpeg").toUpperCase();
    assert(["JPEG", "PNG", "WEBP"].includes(format), "BAD_FORMAT");
    const maxDimension = int(q.maxDimension ?? s.maxDimension, 0, 16384);
    const { image, width, height } = await screenshot(
      this.rpc,
      w,
      {
        region: q.region ? rect : undefined,
        format,
        quality: int(q.quality ?? s.quality, 1, 100),
        cursor: q.cursor === true,
        maxDimension,
      },
      remaining(end),
    );
    const f = {
      id: randomUUID(),
      rect,
      w: width,
      h: height,
      target: w.id,
      geometry: geometry(w),
      at: Date.now(),
    };
    return { frame: f, format, image };
  }
  async step(
    s: Session,
    t: Target,
    q: Obj,
    a: string,
    end: number,
    held: Map<string, PreparedInput>,
    signal?: AbortSignal,
    batch = false,
  ) {
    const sleep = async (ms: number) => {
      assert(Date.now() + ms <= end, "TIMEOUT");
      await delay(ms);
    };
    if (a === "wait") {
      await sleep(fixedWaitMs(q.ms, this.cfg));
      return { waited: q.ms };
    }

    if (a === "snapshot" || (a === "diff" && q.snapshotId !== undefined)) {
      assert(this.ax, "UNSUPPORTED");
      return this.ax.local(s, q);
    }
    const gated = a === q.action && waiting(q);
    if (gated) assert(!held.size, "WAIT_DURING_HOLD");
    const w = gated
      ? await awaitReady(
          q,
          end,
          this.cfg,
          (until) => this.current(t, until),
          (until) => this.poll(t, until),
          signal,
        )
      : await this.current(t, end, a === "info" && q.diagnostic === true);
    assert(!signal?.aborted, "CLIENT_DISCONNECTED");
    if (a === "info" && this.ax)
      return {
        ...w,
        accessibility: await this.ax.probe(
          t,
          this.appKey(t),
          end,
          probeMode(q),
        ),
      };
    if (a === "info" || standalone.includes(a)) return w;
    if (treeActions.includes(a)) {
      assert(this.ax, "UNSUPPORTED");
      return this.ax.read(s, t, this.appKey(t), q, end, {
        win: w,
        current: () => this.current(t, end),
      });
    }
    if (
      gated &&
      q.when !== undefined &&
      !Object.entries(obj(q.when)).every(([k, v]) => w[k as keyof Win] === v)
    )
      return { skipped: true };

    if (a === "shot") {
      const pic = await this.capture(w, s, q, end);
      s.frame = pic.frame;
      return pic;
    }
    if (a === "wait-stable" || a === "wait-change") {
      const ms = int(q.interval ?? 300, 100, 5000),
        need = int(q.samples ?? 3, 2, 20);
      let matches = 1,
        prev = (await this.capture(w, s, q, end)).image;
      for (;;) {
        await sleep(ms);
        const fresh = await this.current(t, end);
        assert(geometry(w) === geometry(fresh), "WINDOW_CHANGED");
        const next = (await this.capture(w, s, q, end)).image;
        matches = prev === next ? matches + 1 : 1;
        if (a === "wait-change" ? next !== prev : matches >= need)
          return { condition: a, met: true };
        prev = next;
      }
    }
    if (!isInput(a)) {
      s.frame = undefined;
      this.ax?.invalidate(t);
      if (a === "focus") return activateWindow(this.rpc, t, remaining(end));
      if (!this.native)
        throw new Fault("UNSUPPORTED", { backend: "win32", dispatched: false });
      const handle = this.handles.get(t);
      if (!handle || !handle.verify(w))
        throw new Fault("NATIVE_HANDLE_UNAVAILABLE", { dispatched: false });
      return handle.change(a, q, end);
    }
    const deliver = async () => {
      usable(w);
      if (q.foreground) assert(w.focused, "FOCUS_REQUIRED");
      const element = isElementInput(q);
      if (element) {
        assert(this.ax, "UNSUPPORTED");
        assert(!held.size, "ELEMENT_DURING_HOLD");
      }
      const req = element ? this.ax!.actionRequest(s, t, q) : input(w, s, q, a);
      const pair = isKeyboard(a)
        ? "key:" + String(q.key).toLowerCase()
        : "button:" + String(q.button ?? "left").toLowerCase();
      const down = ["keydown", "down", "hold"].includes(a),
        up = ["keyup", "up"].includes(a);
      const duration = a === "hold" ? int(q.duration ?? 300, 1, 3000) : 0;
      if (up) assert(held.has(pair), "UNMATCHED_UP");
      if (down) {
        assert(!held.has(pair), "DUPLICATE_DOWN");
        held.set(pair, input(w, s, q, a === "down" ? "up" : "keyup"));
      }
      s.frame = undefined;
      this.ax?.invalidate(t);
      const r = await req(this.rpc, remaining(end)).catch((e: unknown) => {
        // A capability rejection happened locally. There is no matching release to send.
        if (
          down &&
          e instanceof Fault &&
          (e.details as Obj | undefined)?.rpcDispatched === false
        )
          held.delete(pair);
        throw e;
      });
      if (up) held.delete(pair);
      if (duration) {
        await sleep(duration);
        const release = held.get(pair)!;
        await release(this.rpc, remaining(end));
        held.delete(pair);
      }
      return { report: receipt(r, !!q.foreground, element), verified: false };
    };
    return gated && q.foreground && !batch
      ? this.locks.run(["foreground"], deliver, s)
      : deliver();
  }

  async execute(s: Session, q: Obj, end: number, signal?: AbortSignal) {
    const t = s.target;
    assert(t, "NO_TARGET");
    const batch = q.action === "run";
    const summarize = batch && q.summary === true;
    const started = Date.now();
    if (batch) validateWait(q, false);
    const raw = batch ? q.steps : [q];
    assert(
      Array.isArray(raw) && raw.length > 0 && raw.length <= 100,
      "BAD_BATCH",
    );
    const steps = raw.map((v, index) => {
      try {
        const step = obj(v);
        stepWaitSeconds(step, this.cfg, batch ? index + 1 : undefined);
        return {
          q: step,
          a: plan(step, batch, this.ax?.config.maxRegexLength),
        };
      } catch (e) {
        if (!summarize || !(e instanceof Fault)) throw e;
        throw new Fault(e.code, {
          ...(e.details && typeof e.details === "object" ? e.details : {}),
          step: index + 1,
          total: raw.length,
          completed: 0,
          skipped: 0,
          failed: 1,
          elapsedMs: Date.now() - started,
          dispatched: false,
        });
      }
    });
    const keys = ["window:" + t.id];
    if ((batch || !waiting(q)) && steps.some((x) => x.q.foreground))
      keys.push("foreground");
    return this.locks.run(
      keys,
      async () => {
        const held = new Map<string, PreparedInput>();
        const results: unknown[] = [];
        let bytes = 0,
          skipped = 0;
        try {
          for (const { q: step, a } of steps) {
            assert(!signal?.aborted, "CLIENT_DISCONNECTED");
            const ms = int(step.delay ?? 0, 0, 10000);
            if (step.when !== undefined) {
              const w = await this.current(t, end),
                cond = obj(step.when);
              assert(
                Object.keys(cond).length > 0 &&
                  Object.keys(cond).every(
                    (k) =>
                      [
                        "focused",
                        "state",
                        "title",
                        "onScreen",
                        "pointerInside",
                      ].includes(k) &&
                      (k !== "pointerInside" || typeof cond[k] === "boolean"),
                  ),
                "BAD_CONDITION",
              );
              if (
                !Object.entries(cond).every(
                  ([key, v]) => w[key as keyof Win] === v,
                )
              ) {
                skipped++;
                results.push({ skipped: true });
                continue;
              }
            }
            let value: unknown;
            const retries = int(step.retries ?? 0, 0, 2);
            assert(
              !retries || ["shot", "info", ...standalone].includes(a),
              "RETRY_NOT_SAFE",
            );
            for (let attempt = 0; ; attempt++) {
              try {
                value = await this.step(
                  s,
                  t,
                  step,
                  a,
                  end,
                  held,
                  signal,
                  batch,
                );
                break;
              } catch (e) {
                if (
                  attempt >= retries ||
                  !(e instanceof Fault) ||
                  !["RPC_FAILED", "RPC_TIMEOUT"].includes(e.code)
                )
                  throw e;
                await delay(100);
              }
            }
            if (ms) {
              assert(Date.now() + ms <= end, "TIMEOUT");
              await delay(ms);
            }
            if (step.shot && a !== "shot")
              value = {
                result: value,
                snapshot: await this.step(s, t, step, "shot", end, held),
              };
            if (summarize) {
              results.push(null);
              continue;
            }
            bytes += JSON.stringify(value).length;
            assert(bytes <= 24000000, "RESULT_TOO_LARGE");
            results.push(value);
          }
          assert(!held.size, "UNPAIRED_INPUT");
          if (summarize)
            return {
              ok: true,
              total: steps.length,
              completed: results.length - skipped,
              skipped,
              failed: 0,
              elapsedMs: Date.now() - started,
            };
          return batch ? results : results[0];
        } catch (e) {
          if (e instanceof Fault && e.code === "TARGET_GONE") this.ax?.gone(t);
          if (batch)
            throw new Fault(e instanceof Fault ? e.code : "STEP_FAILED", {
              ...(e instanceof Fault && typeof e.details === "object"
                ? e.details
                : {}),
              completed: results.length - (summarize ? skipped : 0),
              ...(summarize
                ? {
                    skipped,
                    failed: 1,
                    total: steps.length,
                    elapsedMs: Date.now() - started,
                  }
                : {}),
              step: summarize
                ? Math.min(results.length + 1, steps.length)
                : results.length + 1,
            });
          throw e;
        } finally {
          let failed = false;
          for (const r of [...held.values()].reverse()) {
            try {
              this.ax?.invalidate(t);
              await r(this.rpc, 2000);
            } catch {
              failed = true;
            }
          }
          if (failed) throw new Fault("RELEASE_UNCONFIRMED");
        }
      },
      s,
    );
  }
}
