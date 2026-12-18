import { checkedRpc, cleanup, type Budget } from "./execution/budget.ts";
import {
  markSent,
  protectTarget,
  stepFinished,
  stepStart,
} from "./manager/stop.ts";
import { WindowAccess, clicks } from "./manager/window-access.ts";
import { privileges } from "./privilege.ts";
import type { SnapshotCache } from "./snapshot-cache.ts";
import { windowInfo } from "./window-diagnostics.ts";
import { randomUUID } from "node:crypto";
import { setTimeout as delay } from "node:timers/promises";
import {
  assert,
  Fault,
  int,
  str,
  obj,
  type Obj,
  type Target,
  type Session,
} from "./core.ts";
import { Accessibility, type AccessibilityConfig } from "./accessibility.ts";
import { probeMode, type ProbeMode } from "./probe-manager.ts";
import { treeActions } from "./tree.ts";
import { geometry, rectangle, usable } from "./geometry.ts";
import {
  input,
  isElementInput,
  isInput,
  isKeyboard,
  pairedInput,
  plan,
} from "./input.ts";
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

async function pause(ms: number, signal?: AbortSignal) {
  try {
    await delay(ms, undefined, { signal });
  } catch (e) {
    if (signal?.aborted) throw new Fault("CLIENT_DISCONNECTED");
    throw e;
  }
}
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
  private readonly access: WindowAccess;
  private readonly snapshots?: SnapshotCache;
  readonly instance: string;
  private readonly pid?: number;
  private closed = false;
  releaseUnconfirmed = false;
  inputPairs: boolean | null = null;
  get locks() {
    return this.access.locks;
  }
  privilege(target?: Target, diagnostic = false) {
    return privileges(
      this.native?.processLevel,
      this.pid,
      target?.pid,
      diagnostic,
    );
  }
  private link(t: Target) {
    assert(!this.closed, "STALE_EXECUTOR");
    this.snapshots?.bind(t, this.instance);
    return this.access.link(
      this.instance,
      t,
      (target) => this.ax?.invalidate(target),
      this.handles.get(t)?.identity,
    );
  }
  close() {
    this.closed = true;
    this.access.observe(this.instance, []);
    this.ax?.close();
    this.snapshots?.retire(this.instance);
  }
  rpc: Rpc;
  readonly native?: NativeWindows;
  readonly cfg: WaitConfig;
  private handles = new WeakMap<Target, NativeWindow>();
  private shared?: Promise<Map<string, Win>>;

  readonly ax?: Accessibility;
  constructor(
    rpc: Rpc,
    native?: NativeWindows,
    cfg: WaitConfig & {
      accessibility?: AccessibilityConfig;
      rpcSeconds?: number;
    } = defaults,
    execution?: {
      instance: string;
      pid?: number;
      access: WindowAccess;
      snapshots: SnapshotCache;
    },
  ) {
    this.access = execution?.access ?? new WindowAccess();
    this.instance = execution?.instance ?? "";
    this.pid = execution?.pid;
    this.snapshots = execution?.snapshots;
    if (cfg.accessibility)
      this.ax = new Accessibility(
        cfg.accessibility,
        (...args) => this.rpc(...args),
        (cfg.rpcSeconds ?? 8) * 1000,
        this.snapshots,
      );
    this.rpc = checkedRpc(rpc);
    this.native = native;
    this.cfg = cfg;
  }
  bind(ws: Win[], q: Obj) {
    const t = resolve(ws, q);
    const w = ws.find((v) => v.id === t.id)!;
    const handle = this.native?.bind(w);
    if (handle) this.handles.set(t, handle);
    this.link(t);
    this.ax?.locate(t, w);
    return t;
  }
  identity(t: Target) {
    return this.handles.get(t)?.identity;
  }
  async verifiedIdentity(t: Target, end: number) {
    const w = await this.current(t, end);
    const handle = this.handles.get(t);
    assert(handle?.identity && handle.verify(w), "WINDOW_IDENTITY_UNKNOWN");
    return handle.identity;
  }
  reserve(t: Target, owner: string) {
    return this.access.reserve(this.link(t), owner);
  }
  ownerOf(t: Target) {
    return this.locks.held
      .get(this.access.lock(this.link(t)))
      ?.owner.slice(0, 24);
  }
  occupied(t: Target, foreground: boolean) {
    return (
      this.locks.held.has(this.access.lock(this.link(t))) ||
      (foreground && this.locks.held.has("foreground"))
    );
  }
  checkpoint(t: Target) {
    const h = this.handles.get(t);
    return h?.identity
      ? { identity: h.identity, bounds: JSON.stringify(h.read().bounds) }
      : undefined;
  }
  checkAccess(t: Target, owner: string) {
    this.access.check(this.link(t), owner);
  }
  probeBound(
    t: Target,
    end: number,
    mode: ProbeMode = "auto",
    options: Obj = {},
    owner = "",
  ) {
    const link = this.link(t);
    if (this.access.blocked(link, owner)) {
      if (mode === "manual") this.access.check(link, owner);
      mode = "skip";
    }
    return this.ax?.probe(
      t,
      end,
      mode,
      (start) =>
        this.locks.run([this.access.lock(link)], () => {
          this.access.check(link, owner);
          return start();
        }),
      options,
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
    const windows = await listWindows(this.rpc, remaining(end));
    assert(!this.closed, "STALE_EXECUTOR");
    this.access.observe(this.instance, windows);
    this.ax?.observe(windows);
    const filtered = select(windows, q);
    return q.privilege
      ? filtered.map((w) => ({ ...w, privilege: this.privilege(w) }))
      : filtered;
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
    this.access.observeGeometry(this.link(t), geometry(w));
    this.ax?.locate(t, w);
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
    protectTarget(
      t.pid,
      isInput(a) ||
        ![
          "wait",
          "info",
          "shot",
          "wait-stable",
          "wait-change",
          ...standalone,
          ...treeActions,
        ].includes(a),
      q.foreground === true,
    );
    const sleep = async (ms: number) => {
      assert(Date.now() + ms <= end, "TIMEOUT");
      await pause(ms, signal);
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
    const link = this.link(t);
    if (a === "info") {
      if (q.forceProbe) this.access.check(link, s.owner);
      return {
        ...w,
        privilege: this.privilege(t, q.diagnostic === true),
        accessibility: await this.ax?.probe(t, end, probeMode(q), undefined, q),
      };
    }
    if (standalone.includes(a)) return w;
    if (treeActions.includes(a)) {
      assert(this.ax, "UNSUPPORTED");
      return this.ax.read(s, t, q, end, {
        win: w,
        current: () => this.current(t, end),
        beforeCapture: () => this.access.check(link, s.owner),
      });
    }
    if (
      gated &&
      q.when !== undefined &&
      !Object.entries(obj(q.when)).every(([k, v]) => w[k as keyof Win] === v)
    )
      return { skipped: true };

    if (a === "shot") {
      const revision = link.revision;
      const pic = await this.capture(w, s, q, end);
      assert(!this.closed, "STALE_EXECUTOR");
      // A concurrent click may have changed the screen while the shot was in flight.
      if (link.revision === revision) {
        s.frame = pic.frame;
        this.access.remember(s, link);
      } else s.frame = undefined;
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
      this.access.changed(link);
      try {
        protectTarget(t.pid, true, q.foreground === true);
        if (a === "focus") {
          markSent();
          return await activateWindow(this.rpc, t, remaining(end));
        }
        if (!this.native)
          throw new Fault("UNSUPPORTED", {
            backend: "win32",
            dispatched: false,
          });
        const handle = this.handles.get(t);
        if (!handle || !handle.verify(w))
          throw new Fault("NATIVE_HANDLE_UNAVAILABLE", { dispatched: false });
        markSent();
        return await handle.change(a, q, end);
      } finally {
        this.access.changed(link);
      }
    }
    const deliver = async () => {
      protectTarget(t.pid, true, q.foreground === true);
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
      if (down) assert(!held.has(pair), "DUPLICATE_DOWN");
      const releaseInput = down
        ? input(w, s, q, a === "down" ? "up" : "keyup")
        : undefined;
      s.frame = undefined;
      if (clicks.has(a)) this.access.click(link, s.owner);
      this.access.changed(link);
      try {
        const timeout = remaining(end);
        markSent();
        if (releaseInput) held.set(pair, releaseInput);
        const r = await req(this.rpc, timeout).catch((e: unknown) => {
          if (e instanceof Fault) {
            const details = e.details as Obj | undefined;
            const rejected =
              details?.rpcDispatched === false ||
              (down && details?.inputRejected === true);
            if (down && rejected) held.delete(pair);
            throw new Fault(e.code, {
              ...details,
              dispatched: rejected ? false : null,
            });
          }
          throw e;
        });
        if (up) held.delete(pair);
        if (duration) {
          await sleep(duration);
          const release = held.get(pair)!;
          await cleanup(() => release(this.rpc, remaining(end)));
          held.delete(pair);
        }
        try {
          return {
            report: receipt(r, !!q.foreground, element),
            dispatched: true,
            verified: false,
          };
        } catch (e) {
          if (e instanceof Fault)
            throw new Fault(e.code, { dispatched: true, verified: false });
          throw e;
        }
      } finally {
        // Screenshots may overlap a write. Keep the pixels readable but revoke their coordinates.
        this.access.changed(link);
      }
    };
    return gated && q.foreground && !batch
      ? this.locks.run(["foreground"], deliver, s)
      : deliver();
  }

  async execute(
    s: Session,
    q: Obj,
    end: number,
    signal?: AbortSignal,
    budget?: Budget,
  ) {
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
        const a = plan(step, batch, this.ax?.config.maxRegexLength);
        if (this.inputPairs === false && pairedInput.includes(a))
          throw new Fault("UNSUPPORTED", {
            feature: "inputPairs",
            rpcDispatched: false,
            dispatched: false,
            ...(batch ? { step: index + 1, completed: 0 } : {}),
          });
        return { q: step, a };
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
    budget?.preflight(steps, (step) => !!this.ax?.requiresCapture(s, step));
    const link = this.link(t);
    assert(!s.executor || s.executor === this.instance, "STALE_EXECUTOR");
    // Reject a conflicting batch before its first side effect, including mixed steps.
    if (
      steps.some(
        ({ q: step, a }) =>
          clicks.has(a) ||
          step.forceProbe ||
          (treeActions.includes(a) && this.ax?.requiresCapture(s, step)),
      )
    )
      this.access.check(link, s.owner);
    const readOnly =
      q.action === "shot" ||
      q.action === "snapshot" ||
      (treeActions.includes(String(q.action)) && q.snapshotId !== undefined);
    const keys = !batch && readOnly ? [] : [this.access.lock(link)];
    if ((batch || !waiting(q)) && steps.some((x) => x.q.foreground))
      keys.push("foreground");
    return this.locks.run(
      keys,
      async () => {
        const held = new Map<string, PreparedInput>();
        let failure: string | undefined;
        const results: unknown[] = [];
        let bytes = 0,
          skipped = 0;
        try {
          for (const { q: step, a } of steps) {
            stepStart();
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
                stepFinished();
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
            const run = budget?.operation(a);
            for (let attempt = 0; ; attempt++) {
              try {
                const execute = () =>
                  this.step(s, t, step, a, end, held, signal, batch);
                value = await (run ? run(execute) : execute());
                break;
              } catch (e) {
                if (
                  attempt >= retries ||
                  !(e instanceof Fault) ||
                  !["RPC_FAILED", "RPC_TIMEOUT"].includes(e.code)
                )
                  throw e;
                await pause(100, signal);
              }
            }
            stepFinished();
            if (ms) {
              assert(Date.now() + ms <= end, "TIMEOUT");
              await pause(ms, signal);
            }
            if (step.shot && a !== "shot") {
              const take = () =>
                this.step(s, t, step, "shot", end, held, signal);
              value = {
                result: value,
                snapshot: await (budget
                  ? budget.operation("shot")(take)
                  : take()),
              };
            }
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
          failure = e instanceof Fault ? e.code : "STEP_FAILED";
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
          let releaseError: string | undefined;
          for (const r of [...held.values()].reverse()) {
            try {
              this.access.changed(link);
              try {
                await r(this.rpc, 2000);
              } finally {
                this.access.changed(link);
              }
            } catch (e) {
              releaseError ??= e instanceof Fault ? e.code : "RELEASE_FAILED";
            }
          }
          if (releaseError) {
            this.releaseUnconfirmed = true;
            throw new Fault("RELEASE_UNCONFIRMED", {
              causeCode: failure,
              releaseCode: releaseError,
              dispatched: null,
            });
          }
          if (steps.some(({ a }) => clicks.has(a)))
            this.access.finish(link, s.owner);
        }
      },
      s,
    );
  }
}
