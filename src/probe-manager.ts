import {
  assert,
  Fault,
  int,
  type Obj,
  type Target,
  type Session,
} from "./core.ts";
import type { Tree } from "./tree.ts";
import type { Entry, SnapshotCache } from "./snapshot-cache.ts";
import { coverage } from "./tree-coverage.ts";

export type ProbeConfig = {
  probeMode: "off" | "sync" | "async";
  probeWaitMs: number;
  probeTimeoutMs: number;
  firstProbeTimeoutMs: number;
  asyncProbeTimeoutMs: number;
};
export type ProbeMode = "auto" | "manual" | "skip" | "info" | "sync" | "async";

export function probeMode(q: Obj): ProbeMode {
  const binding = q.action === "acquire" || q.action === "target";
  assert(q.probeTree === undefined, "BAD_PROBE");
  if (q.noProbe !== undefined)
    assert(binding && typeof q.noProbe === "boolean", "BAD_PROBE");
  if (q.forceProbe !== undefined)
    assert(
      (binding || q.action === "info") && typeof q.forceProbe === "boolean",
      "BAD_PROBE",
    );
  if (q.probeMode !== undefined)
    assert(
      binding &&
        ["off", "async", "sync"].includes(String(q.probeMode)) &&
        typeof q.probeMode === "string",
      "BAD_PROBE",
    );
  assert(
    !(q.noProbe && q.forceProbe) &&
      !(q.probeMode !== undefined && (q.noProbe || q.forceProbe)),
    "PROBE_CONFLICT",
  );
  if (q.probeTimeoutMs !== undefined) {
    assert(
      (binding || (q.action === "info" && q.forceProbe)) &&
        !q.noProbe &&
        q.probeMode !== "off",
      "BAD_PROBE",
    );
    int(q.probeTimeoutMs, 100, 60000);
  }
  if (
    q.action === "acquire" &&
    (q.forceProbe ||
      q.probeMode === "sync" ||
      q.probeMode === "async" ||
      q.probeTimeoutMs !== undefined)
  )
    assert(
      q.target !== undefined ||
        q.pid !== undefined ||
        q.title !== undefined ||
        q.windowId !== undefined,
      "PROBE_TARGET_REQUIRED",
    );
  if (q.forceProbe) return "manual";
  if (q.noProbe || q.probeMode === "off") return "skip";
  if (q.probeMode === "sync" || q.probeMode === "async") return q.probeMode;
  return q.action === "info" ? "info" : "auto";
}
export type ReadStats = {
  firstGetTree: boolean;
  timeoutMs: number;
  rpcMs?: number;
  parseMs?: number;
};
type Summary = {
  status: string;
  coverage: string;
  elapsedMs?: number;
  timing?: ReadStats;
} & Partial<Omit<ReturnType<typeof coverage>, "coverage" | "status">>;
type Source = "probe" | "snapshot" | "cache" | "backend" | "skipped" | "shared";
type Job = {
  started: number;
  done: Promise<Summary>;
  stale: boolean;
  timing: ReadStats;
};
type Decision =
  | { value: Summary; source: Source }
  | { job: Job; source: "probe" | "shared"; revoked: number };
export type ProbeGuard = (start: () => Promise<Decision>) => Promise<Decision>;
const windowKey = (t: Target) => JSON.stringify([t.id, t.epoch, t.pid]);
function unknown(status = "unknown"): Summary {
  return { status, coverage: "unknown" };
}
function outcome(e: unknown) {
  const code = e instanceof Fault ? e.code : "";
  if (code === "UNSUPPORTED") return unknown("unsupported");
  if (code === "ACCESS_DENIED") return unknown("access_denied");
  if (code === "RPC_TIMEOUT" || code === "TIMEOUT") return unknown("timeout");
  return unknown();
}
async function bounded<T>(promise: Promise<T>, until: number) {
  const left = until - Date.now();
  if (left <= 0) return;
  let timer: NodeJS.Timeout | undefined;
  try {
    return await Promise.race([
      promise,
      new Promise<undefined>((resolve) => {
        timer = setTimeout(() => resolve(undefined), left);
      }),
    ]);
  } finally {
    clearTimeout(timer);
  }
}

// One probe manager per execution generation. Only a real read consumes the first-call budget.
export class ProbeManager {
  backendSupported?: boolean;
  private results = new Map<string, { value: Summary; until: number }>();
  private jobs = new Map<string, Job>();
  private first = true;
  private cfg: ProbeConfig;
  private cache: SnapshotCache;
  private read: (t: Target, timing: ReadStats) => Promise<Tree>;
  private rpcLimit: number;
  constructor(
    config: ProbeConfig,
    cache: SnapshotCache,
    read: ProbeManager["read"],
    rpcLimit = 8000,
  ) {
    this.cfg = config;
    this.cache = cache;
    this.read = read;
    this.rpcLimit = rpcLimit;
  }
  sweep(live?: Map<string, Session>) {
    const now = Date.now();
    for (const [key, v] of this.results)
      if (v.until <= now) this.results.delete(key);
    if (!live || !this.jobs.size) return;
    const active = new Set<string>();
    for (const s of live.values())
      if (s.target) active.add(windowKey(s.target));
    for (const [key, job] of this.jobs) if (!active.has(key)) job.stale = true;
  }
  forget(t: Target) {
    const key = windowKey(t);
    this.results.delete(key);
    const job = this.jobs.get(key);
    if (job) job.stale = true;
  }
  observe(windows: Target[]) {
    if (!this.results.size && !this.jobs.size) return;
    const seen = new Set(windows.map(windowKey));
    for (const key of this.results.keys())
      if (!seen.has(key)) this.results.delete(key);
    for (const [key, job] of this.jobs) if (!seen.has(key)) job.stale = true;
  }
  close() {
    this.results.clear();
    this.jobs.clear();
  }
  private note(key: string, value: Summary) {
    const stable =
      value.status === "available" || value.status === "unsupported";
    this.results.set(key, {
      value,
      until: stable ? Infinity : Date.now() + 30000,
    });
  }
  private reuse(t: Target, key: string): Decision | undefined {
    const tree = this.cache.probeTree(t);
    const hit = this.results.get(key);
    if (tree)
      return {
        value: {
          ...coverage(tree),
          timing: hit?.value.timing,
          elapsedMs: hit?.value.elapsedMs,
        },
        source: "snapshot",
      };
    if (hit && hit.until > Date.now())
      return { value: hit.value, source: "cache" };
  }
  private begin<T extends { tree: Tree }>(
    key: string,
    timeoutMs: number,
    run: (timing: ReadStats) => Promise<T>,
  ) {
    const timing = {
      firstGetTree: this.first,
      timeoutMs: Math.min(timeoutMs, this.rpcLimit),
    };
    this.first = false;
    const started = Date.now();
    const read = run(timing);
    const done: Promise<Summary> = read
      .then((data) => coverage(data.tree))
      .catch(outcome)
      .then((result) => {
        if (this.jobs.get(key) !== job) return unknown();
        this.jobs.delete(key);
        if (job.stale) return unknown();
        const value = { ...result, timing, elapsedMs: Date.now() - started };
        this.note(key, value);
        return value;
      });
    const job: Job = { started, timing, stale: false, done };
    this.jobs.set(key, job);
    return { job, read };
  }

  // A formal read needs a full tree and a new session-scoped snapshot. Drain
  // the lightweight RPC first, so its result cannot revoke a newer tree.
  async capture(
    t: Target,
    end: number,
    run: (timing: ReadStats) => Promise<Entry>,
  ) {
    const key = windowKey(t);
    const pending = this.jobs.get(key);
    if (pending) assert(await bounded(pending.done, end), "TIMEOUT");
    const ms = end - Date.now();
    assert(ms > 0, "TIMEOUT");
    this.results.delete(key);
    const { job, read } = this.begin(key, ms, run);
    try {
      return await read;
    } finally {
      await job.done;
    }
  }

  async probe(
    t: Target,
    end: number,
    mode: ProbeMode,
    guard: ProbeGuard = (start) => start(),
    options: Obj = {},
  ) {
    const start = Date.now(),
      key = windowKey(t);
    const selected = mode === "auto" ? this.cfg.probeMode : mode;
    const force = selected === "manual",
      background = selected === "async";
    const budget = () =>
      Math.min(
        this.rpcLimit,
        Number(
          options.probeTimeoutMs ??
            (background
              ? this.cfg.asyncProbeTimeoutMs
              : this.first
                ? this.cfg.firstProbeTimeoutMs
                : this.cfg.probeTimeoutMs),
        ),
      );
    const report = (value: Summary, source: Source, revoked = 0) => {
      const { timing, ...summary } = value;
      return {
        ...summary,
        source,
        cached:
          value.status !== "pending" &&
          ["cache", "snapshot", "shared", "backend"].includes(source),
        backendSupported: this.backendSupported ?? null,
        invalidatedActionableSnapshots: revoked,
        waitedMs: Date.now() - start,
        ...(options.diagnostic ? timing : {}),
      };
    };
    if (this.backendSupported === false)
      return report(unknown("unsupported"), "backend");
    const until = Math.min(
      end,
      start + (background ? this.cfg.probeWaitMs : budget()),
    );
    const finish = async (d: Decision) => {
      if ("value" in d) return report(d.value, d.source);
      const { job, source, revoked } = d;
      const value = await bounded(job.done, until);
      if (value) return report(value, source, revoked);
      return report(
        {
          ...unknown(background ? "pending" : "timeout"),
          elapsedMs: Date.now() - job.started,
          timing: job.timing,
        },
        source,
        revoked,
      );
    };
    const existing = (): Decision | undefined => {
      const active = this.jobs.get(key);
      if (active) return { job: active, source: "shared", revoked: 0 };
      return this.reuse(t, key);
    };
    if (!force) {
      const d = existing();
      if (selected === "skip" || selected === "off" || selected === "info") {
        if (d && "job" in d)
          return report(
            {
              ...unknown("pending"),
              elapsedMs: Date.now() - d.job.started,
              timing: d.job.timing,
            },
            "shared",
          );
        return d ? finish(d) : report(unknown(), "skipped");
      }
      if (d) return finish(d);
    } else {
      const pending = this.jobs.get(key);
      if (pending && !(await bounded(pending.done, until)))
        return report(unknown("timeout"), "skipped");
    }
    // Only the admission check and launch require the window lock.
    try {
      const decision = await guard(async () => {
        if (!force) {
          const d = existing();
          if (d) return d;
        }
        if (this.jobs.has(key)) return { value: unknown(), source: "skipped" };
        const ms = background ? budget() : until - Date.now();
        if (ms <= 0 || Date.now() >= end)
          return { value: unknown("timeout"), source: "skipped" };
        const revoked = force ? this.cache.invalidate(t, false) : 0;
        this.results.delete(key);
        const { job } = this.begin(key, ms, async (timing) => ({
          tree: await this.read(t, timing),
        }));
        return { job, revoked, source: "probe" };
      });
      return finish(decision);
    } catch (e) {
      return report(outcome(e), "skipped");
    }
  }
}
