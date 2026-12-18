import {
  assert,
  Fault,
  int,
  obj,
  type Session,
  type Target,
  type Obj,
} from "./core.ts";
import {
  ProbeManager,
  type ProbeGuard,
  type ProbeMode,
  type ProbeConfig,
  type ReadStats,
} from "./probe-manager.ts";
import { SnapshotCache, type CacheOptions } from "./snapshot-cache.ts";
import { regexHits, type RegexOptions } from "./tree-search.ts";
import { renderDiff } from "./tree-diff-render.ts";
import {
  indexTree,
  renderTree,
  validateTree,
  type TreeOptions,
} from "./tree.ts";
import {
  boundsSpace,
  geometry,
  projectBounds,
  validFrame,
} from "./geometry.ts";
import type { Win } from "./wait.ts";
import type { Rpc } from "./tc/types.ts";
import { getTree, elementInput } from "./tc/accessibility.ts";

export type AccessibilityConfig = TreeOptions &
  CacheOptions &
  RegexOptions &
  ProbeConfig & {
    probeMaxDepth: number;
    probeMaxNodes: number;
    fetchMaxDepth: number;
    fetchMaxNodes: number;
    snapshotMiB: number;
  };
export function validateAccessibility(c: AccessibilityConfig) {
  obj(c);
  assert(typeof c.collapseAnonymous === "boolean", "BAD_FLAG");
  assert(["off", "async", "sync"].includes(c.probeMode), "BAD_PROBE");
  int(c.probeWaitMs, 0, 60000);
  for (const ms of [
    c.probeTimeoutMs,
    c.firstProbeTimeoutMs,
    c.asyncProbeTimeoutMs,
  ])
    int(ms, 100, 60000);
  int(c.probeMaxDepth, 1, 25);
  int(c.probeMaxNodes, 1, 500);
  int(c.fetchMaxDepth, 1, 25);
  int(c.fetchMaxNodes, 1, 5000);
  int(c.maxDepth, 0, 256);
  int(c.maxNodes, 1, 5000);
  int(c.maxChildren, 1, 5000);
  int(c.maxTextLength, 1, 2000);
  int(c.maxOutputChars, 2048, 500000);
  int(c.maxSnapshots, 2, 50);
  int(c.maxRegexLength, 1, 4096);
  int(c.regexTimeoutMs, 10, 5000);
  int(c.cacheSeconds, 1, 600);
  int(c.cacheMiB, 1, 256);
  int(c.snapshotMiB, 1, c.cacheMiB);
}
const MiB = 1024 * 1024;
export class Accessibility {
  readonly config: AccessibilityConfig;
  private rpc: Rpc;
  private windows = new WeakMap<Target, Win["bounds"]>();
  locate(t: Target, w: Win) {
    this.windows.set(t, w.bounds);
  }
  private probes: ProbeManager;
  get backendSupported() {
    return this.probes.backendSupported;
  }
  set backendSupported(value: boolean | undefined) {
    this.probes.backendSupported = value;
  }
  private cache: SnapshotCache;
  onRead?: (stats: ReadStats, probe: boolean, status: string) => void;
  constructor(
    config: AccessibilityConfig,
    rpc: Rpc,
    rpcLimit?: number,
    cache = new SnapshotCache(config),
  ) {
    this.config = config;
    this.cache = cache;
    this.rpc = rpc;
    this.probes = new ProbeManager(
      config,
      this.cache,
      async (t, timing) => (await this.fetch(t, timing, true)).tree,
      rpcLimit,
    );
  }
  private async fetch(t: Target, timing: ReadStats, probe: boolean) {
    const c = this.config;
    const started = performance.now();
    let status = "OK";
    try {
      const bounds = this.windows.get(t);
      const { snapshot, bytes } = await getTree(
        async (...args) => {
          try {
            return await this.rpc(...args);
          } finally {
            timing.rpcMs = Math.round(performance.now() - started);
          }
        },
        t,
        {
          maxDepth: probe ? c.probeMaxDepth : c.fetchMaxDepth,
          maxNodes: probe ? c.probeMaxNodes : c.fetchMaxNodes,
          maxBytes: c.snapshotMiB * MiB,
        },
        timing.timeoutMs,
      );
      return { tree: indexTree(snapshot, bounds), bytes };
    } catch (e) {
      status = e instanceof Fault ? e.code : "ERROR";
      throw e;
    } finally {
      timing.parseMs = Math.max(
        0,
        Math.round(performance.now() - started) - (timing.rpcMs ?? 0),
      );
      this.onRead?.(timing, probe, status);
    }
  }
  probe(
    t: Target,
    end: number,
    mode: ProbeMode,
    guard?: ProbeGuard,
    options?: Obj,
  ) {
    return this.probes.probe(t, end, mode, guard, options);
  }
  sweep(live?: Map<string, Session>) {
    this.cache.sweep(live);
    this.probes.sweep(live);
  }
  observe(windows: Target[]) {
    this.probes.observe(windows);
  }
  close() {
    this.probes.close();
  }
  discard(s: Session) {
    this.cache.discard(s);
  }
  gone(t: Target) {
    this.probes.forget(t);
    this.cache.gone(t);
  }
  invalidate(t: Target) {
    this.probes.forget(t);
    this.cache.invalidate(t);
  }
  local(s: Session, q: Obj) {
    if (q.action === "snapshot") return this.cache.manage(s, q);
    const baseline = this.cache.require(s, q.from),
      fresh = this.cache.require(s, q.snapshotId);
    const result = renderDiff(baseline.tree, fresh.tree, q, this.config);
    this.cache.touch(baseline);
    this.cache.touch(fresh);
    return result;
  }
  actionRequest(s: Session, t: Target, q: Obj) {
    this.sweep();
    const entry = this.cache.latest(s);
    assert(
      entry?.actionable &&
        entry.target === t &&
        entry.tree.snapshotId === q.snapshotId,
      "STALE_SNAPSHOT",
    );
    const node = entry.tree.byId.get(String(q.id));
    assert(node, "ELEMENT_NOT_FOUND");
    assert(!node.states.includes("disabled"), "ELEMENT_DISABLED");
    assert(q.action === "click" || q.action === "set", "BAD_ELEMENT_ACTION");
    if (q.action === "set")
      assert(typeof q.value === "string", "VALUE_REQUIRED");
    return elementInput(
      entry.backendSnapshotId,
      node.id,
      !!q.foreground,
      q.action === "set"
        ? { kind: "set", value: q.value as string }
        : { kind: "click" },
    );
  }
  requiresCapture(s: Session, q: Obj) {
    if (q.action === "snapshot" || q.snapshotId !== undefined) return false;
    if (q.action === "diff" || q.refresh) return true;
    if (q.action === "element" || q.node !== undefined || Number(q.offset) > 0)
      return false;
    const latest = this.cache.latest(s);
    return !latest || latest.dirty;
  }
  private async capture(
    s: Session,
    t: Target,
    end: number,
    initial: string,
    current: () => Promise<Win>,
  ) {
    return this.probes.capture(t, end, async (timing) => {
      assert(end > Date.now(), "TIMEOUT");
      this.cache.invalidate(t, false);
      const data = await this.fetch(t, timing, false);
      assert(geometry(await current()) === initial, "WINDOW_CHANGED");
      return this.cache.save(s, t, { ...data, geometry: initial });
    });
  }
  async read(
    s: Session,
    t: Target,
    q: Obj,
    end: number,
    view: { win: Win; current: () => Promise<Win>; beforeCapture?: () => void },
  ): Promise<Obj> {
    validateTree(q, this.config.maxRegexLength);
    if (
      q.action === "snapshot" ||
      (q.action === "diff" && q.snapshotId !== undefined)
    )
      return this.local(s, q);
    const initial = geometry(view.win);
    const capture = () => {
      view.beforeCapture?.();
      return this.capture(s, t, end, initial, view.current);
    };
    if (q.action === "diff") {
      const baseline =
        q.from === undefined
          ? this.cache.latest(s)
          : this.cache.require(s, q.from);
      assert(baseline, "DIFF_BASELINE_MISSING");
      if (q.node !== undefined)
        assert(baseline.tree.byId.has(String(q.node)), "ELEMENT_NOT_FOUND");
      return this.cache.using(baseline, async () => {
        const fresh = await capture();
        return renderDiff(baseline.tree, fresh.tree, q, this.config);
      });
    }
    const space = boundsSpace(q);
    if (space === "screenshot") validFrame(view.win, s, q);
    let entry =
      q.snapshotId !== undefined
        ? this.cache.require(s, q.snapshotId)
        : this.cache.latest(s);
    if (q.snapshotId === undefined && entry?.dirty) entry = undefined;
    if (q.action === "element" || q.node !== undefined || Number(q.offset) > 0)
      assert(entry && !q.refresh, "STALE_SNAPSHOT");
    if (!entry || q.refresh) entry = await capture();
    const selected = entry;
    if (space) assert(selected.geometry === initial, "STALE_SNAPSHOT");
    return this.cache.using(selected, async () => {
      const hits = q.regex
        ? await regexHits(selected.tree, q, this.config.regexTimeoutMs, end)
        : undefined;
      return renderTree(
        selected.tree,
        q,
        this.config,
        space ? projectBounds(view.win, s, q, space) : undefined,
        hits,
      );
    });
  }
}
