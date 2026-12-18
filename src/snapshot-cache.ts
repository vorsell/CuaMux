import { randomUUID } from "node:crypto";
import { Fault, assert, type Session, type Target, type Obj } from "./core.ts";
import type { Tree } from "./tree.ts";
const MiB = 1048576;
const instance = randomUUID();
let sequence = 0n;
export type CacheOptions = {
  cacheSeconds: number;
  cacheMiB: number;
  maxSnapshots: number;
};
type Capture = { tree: Tree; bytes: number; geometry: string };
export type Entry = Capture & {
  session: Session;
  target: Target;
  backendSnapshotId: string;
  createdAt: number;
  lastUsed: number;
  current: boolean;
  actionable: boolean;
  dirty: boolean;
  holds: number;
};
// Map insertion order tracks LRU only. Neither a touch nor deletion promotes a historical entry.
export class SnapshotCache {
  private entries = new Map<string, Entry>();
  private cfg: CacheOptions;
  private instances = new WeakMap<Target, string>();
  bind(t: Target, instance: string) {
    const prev = this.instances.get(t);
    assert(prev === undefined || prev === instance, "STALE_EXECUTOR");
    this.instances.set(t, instance);
  }
  private same(t: Target, other: Target) {
    return (
      t.pid === other.pid &&
      t.id === other.id &&
      t.epoch === other.epoch &&
      this.instances.get(t) === this.instances.get(other)
    );
  }
  retire(instance: string) {
    for (const [id, e] of this.entries)
      if (this.instances.get(e.target) === instance) this.entries.delete(id);
  }
  constructor(cfg: CacheOptions) {
    this.cfg = cfg;
  }
  private ttl() {
    return this.cfg.cacheSeconds * 1000;
  }
  sweep(live?: Map<string, Session>) {
    const now = Date.now();
    for (const [id, e] of this.entries)
      if (
        e.target !== e.session.target ||
        (live && live.get(e.session.id) !== e.session) ||
        (!e.holds && now - e.lastUsed >= this.ttl())
      )
        this.entries.delete(id);
  }
  private scoped(s: Session) {
    return [...this.entries.values()].filter((e) => e.session === s);
  }
  discard(s: Session) {
    for (const e of this.scoped(s)) this.entries.delete(e.tree.snapshotId);
  }
  gone(t: Target) {
    for (const [id, e] of this.entries)
      if (this.same(e.target, t)) this.entries.delete(id);
  }
  // Internal peek for a capability summary, never promoted or touched by a different session.
  probeTree(t: Target) {
    this.sweep();
    for (const e of this.entries.values()) {
      if (e.current && e.actionable && this.same(e.target, t)) return e.tree;
    }
  }
  invalidate(t: Target, dirty = true) {
    this.sweep();
    let count = 0;
    for (const e of this.entries.values())
      if (this.same(e.target, t)) {
        if (e.actionable) count++;
        e.actionable = false;
        if (dirty) e.dirty = true;
      }
    return count;
  }
  latest(s: Session) {
    this.sweep();
    return this.scoped(s).find((e) => e.current);
  }
  require(s: Session, id: unknown) {
    this.sweep();
    const e = this.entries.get(String(id));
    assert(e && e.session === s, "STALE_SNAPSHOT");
    return e;
  }
  touch(e: Entry) {
    const id = e.tree.snapshotId;
    assert(this.entries.get(id) === e, "STALE_SNAPSHOT");
    this.entries.delete(id);
    e.lastUsed = Date.now();
    this.entries.set(id, e);
  }
  async using<T>(e: Entry, fn: () => Promise<T>) {
    e.holds++;
    try {
      const result = await fn();
      this.touch(e);
      return result;
    } finally {
      e.holds--;
    }
  }
  save(s: Session, target: Target, data: Capture) {
    this.sweep();
    assert(s.target === target, "TARGET_GONE");
    const own = this.scoped(s),
      current = own.find((e) => e.current);
    const all = [...this.entries.values()];
    const limit = this.cfg.cacheMiB * MiB,
      used = all.reduce((n, e) => n + e.bytes, 0);
    const victims = new Set<Entry>();
    let freed = 0;
    // Plan both limits before committing any eviction. Prefer history to replacing our current.
    const candidates = all.filter((e) => !e.holds && !e.current);
    if (current && !current.holds) candidates.push(current);
    if (own.length >= this.cfg.maxSnapshots) {
      const victim = candidates.find((e) => e.session === s);
      if (!victim)
        throw new Fault("SNAPSHOT_CACHE_FULL", {
          maxSnapshots: this.cfg.maxSnapshots,
        });
      victims.add(victim);
      freed += victim.bytes;
    }
    for (const e of candidates) {
      if (used + data.bytes - freed <= limit) break;
      if (!victims.has(e)) {
        victims.add(e);
        freed += e.bytes;
      }
    }
    if (used + data.bytes - freed > limit)
      throw new Fault("SNAPSHOT_CACHE_FULL", {
        limitMiB: this.cfg.cacheMiB,
        usedMiB: used / MiB,
        requiredMiB: data.bytes / MiB,
        evictableMiB: freed / MiB,
      });
    for (const v of victims) this.entries.delete(v.tree.snapshotId);
    if (current) {
      current.current = false;
      current.actionable = false;
    }
    const id = instance + "-" + String(++sequence).padStart(6, "0"),
      now = Date.now();
    const entry: Entry = {
      ...data,
      tree: { ...data.tree, snapshotId: id },
      backendSnapshotId: data.tree.snapshotId,
      session: s,
      target,
      createdAt: now,
      lastUsed: now,
      current: true,
      actionable: true,
      dirty: false,
      holds: 0,
    };
    this.entries.set(id, entry);
    return entry;
  }
  manage(s: Session, q: Obj) {
    this.sweep();
    if (q.drop !== undefined) {
      const e = this.require(s, q.drop);
      this.entries.delete(e.tree.snapshotId);
    }
    if (q.clear) this.discard(s);
    const snapshots = this.scoped(s)
      .reverse()
      .map((e) => ({
        snapshotId: e.tree.snapshotId,
        current: e.current,
        actionable: e.actionable,
        createdAt: e.createdAt,
        lastUsed: e.lastUsed,
        expiresAt: e.lastUsed + this.ttl(),
        nodeCount: e.tree.nodes.length,
        bytes: e.bytes,
        sourceTruncated: e.tree.sourceTruncated,
      }));
    return {
      snapshots,
      maxSnapshots: this.cfg.maxSnapshots,
      sessionBytes: snapshots.reduce((n, e) => n + e.bytes, 0),
      globalBytes: [...this.entries.values()].reduce((n, e) => n + e.bytes, 0),
      limitMiB: this.cfg.cacheMiB,
    };
  }
}
