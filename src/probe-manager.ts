import { assert, Fault, type Obj, type Target } from "./core.ts";
import type { Tree } from "./tree.ts";
import type { Entry, SnapshotCache } from "./snapshot-cache.ts";

export type ProbeMode = "auto" | "manual" | "skip" | "info";
export function probeMode(q: Obj): ProbeMode {
  const binding = q.action === "acquire" || q.action === "target";
  for (const k of ["noProbe", "forceProbe", "probeTree"]) {
    if (q[k] === undefined) continue;
    assert(
      typeof q[k] === "boolean" &&
        (k === "probeTree"
          ? q.action === "info"
          : binding || (q.action === "info" && k === "forceProbe")),
      "BAD_PROBE",
    );
  }
  const force = q.forceProbe === true || q.probeTree === true;
  assert(!(force && q.noProbe), "PROBE_CONFLICT");
  if (force && q.action === "acquire")
    assert(
      q.target !== undefined ||
        q.pid !== undefined ||
        q.title !== undefined ||
        q.windowId !== undefined,
      "PROBE_TARGET_REQUIRED",
    );
  return force
    ? "manual"
    : q.noProbe
      ? "skip"
      : q.action === "info"
        ? "info"
        : "auto";
}
type Summary = { status: string; nodeCount?: number; elapsedMs?: number };
type Source = "probe" | "snapshot" | "cache" | "backend" | "skipped" | "shared";
type Report = Summary & {
  source: Source;
  cached: boolean;
  backendSupported: boolean | null;
  invalidatedActionableSnapshots: number;
};
export type ProbeGuard = (read: () => Promise<Report>) => Promise<Report>;
const windowKey = (t: Target) => JSON.stringify([t.id, t.epoch, t.pid]);
function outcome(e: unknown): Summary {
  const code = e instanceof Fault ? e.code : "";
  if (code === "UNSUPPORTED") return { status: "unsupported" };
  if (code === "ACCESS_DENIED") return { status: "access_denied" };
  if (code === "RPC_TIMEOUT" || code === "TIMEOUT")
    return { status: "timeout" };
  return { status: "unknown" };
}
function summary(t: Tree): Summary {
  const nodeCount = t.nodes.length;
  const useful = t.nodes.some(
    (n) =>
      n.value ||
      n.actions.length ||
      (n.name && !/^(window|pane|group|custom|title_?bar)$/i.test(n.role)),
  );
  return {
    nodeCount,
    status: !nodeCount ? "empty" : useful ? "available" : "limited",
  };
}

// Share only capability summaries. Neither waiting nor copying a summary extends a tree lease.
export class ProbeManager {
  backendSupported?: boolean;
  private results = new Map<string, { value: Summary; until: number }>();
  private byApp = new Map<string, Promise<Summary>>();
  private byWindow = new Map<string, Promise<Summary>>();
  private cache: SnapshotCache;
  private cfg: { probeOnAcquire: boolean; probeTimeoutMs: number };
  private read: (t: Target, end: number) => Promise<Tree>;
  constructor(
    config: ProbeManager["cfg"],
    cache: SnapshotCache,
    read: ProbeManager["read"],
  ) {
    this.cfg = config;
    this.cache = cache;
    this.read = read;
  }
  sweep() {
    const now = Date.now();
    for (const [k, v] of this.results)
      if (v.until <= now) this.results.delete(k);
  }
  private note(key: string, value: Summary) {
    const stable =
      value.status === "available" || value.status === "unsupported";
    this.results.set(key, {
      value,
      until: stable ? Infinity : Date.now() + 30000,
    });
    return value;
  }
  private track(
    map: Map<string, Promise<Summary>>,
    key: string,
    job: Promise<Summary>,
  ) {
    map.set(key, job);
    void job.then(() => {
      if (map.get(key) === job) map.delete(key);
    });
  }
  // Publish the outcome of a formal capture only after geometry and cache admission succeed.
  async capture(t: Target, key: string, run: () => Promise<Entry>) {
    const started = Date.now();
    const job = run();
    const report = job.then(
      (e) =>
        this.note(key, { ...summary(e.tree), elapsedMs: Date.now() - started }),
      outcome,
    );
    this.track(this.byWindow, windowKey(t), report);
    return job;
  }
  private result(value: Summary, source: Source, invalidated = 0): Report {
    return {
      ...value,
      source,
      cached: ["cache", "snapshot", "shared", "backend"].includes(source),
      backendSupported: this.backendSupported ?? null,
      invalidatedActionableSnapshots: invalidated,
    };
  }
  private reuse(t: Target, key: string) {
    const hit = this.results.get(key);
    if (hit && hit.until > Date.now()) return this.result(hit.value, "cache");
    const tree = this.cache.probeTree(t);
    if (tree) return this.result(this.note(key, summary(tree)), "snapshot");
  }
  private async join(pending: Promise<Summary>, end: number) {
    let timer: NodeJS.Timeout | undefined;
    try {
      const value = await Promise.race([
        pending,
        new Promise<Summary>((resolve) => {
          timer = setTimeout(
            () => resolve({ status: "timeout" }),
            Math.max(0, end - Date.now()),
          );
        }),
      ]);
      return this.result(value, "shared");
    } finally {
      clearTimeout(timer);
    }
  }
  async probe(
    t: Target,
    key: string,
    end: number,
    mode: ProbeMode,
    guard: ProbeGuard = (read) => read(),
  ): Promise<Report> {
    if (this.backendSupported === false)
      return this.result({ status: "unsupported" }, "backend");
    const force = mode === "manual",
      started = Date.now(),
      until = Math.min(end, started + this.cfg.probeTimeoutMs);
    const wk = windowKey(t);
    if (!force) {
      const existing = this.reuse(t, key);
      if (existing) return existing;
      if (mode !== "auto" || !this.cfg.probeOnAcquire)
        return this.result({ status: "unknown" }, "skipped");
      const pending = this.byWindow.get(wk) ?? this.byApp.get(key);
      if (pending) return this.join(pending, until);
    }
    const job = guard(async () => {
      if (!force) {
        const existing = this.reuse(t, key);
        if (existing) return existing;
      }
      if (Date.now() >= until)
        return this.result({ status: "timeout" }, "skipped");
      // A real GetTree supersedes TC references, even when the reply is lost.
      const revoked = force ? this.cache.invalidate(t, false) : 0;
      let value: Summary;
      try {
        value = summary(await this.read(t, until));
      } catch (e) {
        value = outcome(e);
      }
      return this.result(
        this.note(key, { ...value, elapsedMs: Date.now() - started }),
        "probe",
        revoked,
      );
    }).catch((e) => this.result(outcome(e), "skipped"));
    const shared = job.then(({ status, nodeCount, elapsedMs }) => ({
      status,
      nodeCount,
      elapsedMs,
    }));
    if (!this.byWindow.has(wk)) this.track(this.byWindow, wk, shared);
    if (!force) this.track(this.byApp, key, shared);
    return job;
  }
}
