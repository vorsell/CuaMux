import { assert, Fault, Locks, type Session, type Target } from "../core.ts";

export const clicks = new Set([
  "click",
  "double",
  "right",
  "middle",
  "down",
  "up",
  "drag",
]);
type Chain = { owner: string; until: number };
type WindowLink = {
  target: Target;
  instance: string;
  key: string;
  invalidate: (t: Target) => void;
  geometry?: string;
  revision: number;
};

// One per Manager. Local TC references are meaningful only in their executor.
// An exact, verified native identity can additionally tie two executors together.
export class WindowAccess {
  readonly locks = new Locks();
  private links = new Map<string, WindowLink>();
  private chains = new Map<string, Chain>();
  private reserved = new Map<string, { owner: string; count: number }>();
  private frames = new Map<Session, WindowLink>();
  private holdMs: number;
  private now: () => number;
  constructor(holdSeconds = 5, now = Date.now) {
    this.holdMs = holdSeconds * 1000;
    this.now = now;
  }
  private ref(instance: string, t: Target) {
    return JSON.stringify([instance, t.pid, t.id, t.epoch, t.app]);
  }
  link(
    instance: string,
    t: Target,
    invalidate: WindowLink["invalidate"],
    identity?: string,
  ) {
    const id = this.ref(instance, t);
    const prior = this.links.get(id);
    if (prior) {
      if (identity && prior.key.startsWith("native:"))
        assert(prior.key === "native:" + identity, "TARGET_GONE");
      return prior;
    }
    const key = identity ? "native:" + identity : instance ? "tc:" + id : t.id;
    const link = { instance, target: t, key, invalidate, revision: 0 };
    this.links.set(id, link);
    return link;
  }
  lock(link: WindowLink) {
    return "window:" + link.key;
  }
  blocked(link: WindowLink, owner: string) {
    const reserved = this.reserved.get(link.key);
    if (reserved && reserved.owner !== owner) return true;
    const chain = this.chains.get(link.key);
    if (!chain) return false;
    if (chain.until <= this.now()) {
      this.chains.delete(link.key);
      return false;
    }
    return chain.owner !== owner;
  }
  check(link: WindowLink, owner: string) {
    if (this.blocked(link, owner))
      throw new Fault("TARGET_BUSY", {
        reason: "operation_chain",
        dispatched: false,
      });
  }
  // A reservation protects the owner chain without taking the execution lock.
  reserve(link: WindowLink, owner: string) {
    this.check(link, owner);
    const row = this.reserved.get(link.key) ?? { owner, count: 0 };
    row.count++;
    this.reserved.set(link.key, row);
    let released = false;
    return () => {
      if (released) return;
      released = true;
      if (--row.count === 0) this.reserved.delete(link.key);
    };
  }
  // Called inside the same write lock, immediately before an actual button event.
  click(link: WindowLink, owner: string) {
    this.check(link, owner);
    this.chains.set(link.key, { owner, until: Infinity });
  }
  finish(link: WindowLink, owner: string) {
    const chain = this.chains.get(link.key);
    if (chain?.owner === owner && chain.until === Infinity)
      chain.until = this.now() + this.holdMs;
  }
  changed(link: WindowLink) {
    for (const other of this.links.values())
      if (other.key === link.key) {
        other.revision++;
        other.invalidate(other.target);
      }
    for (const [s, other] of this.frames)
      if (other.key === link.key) {
        s.frame = undefined;
        this.frames.delete(s);
      }
  }
  observeGeometry(link: WindowLink, current: string) {
    if (link.geometry !== undefined && link.geometry !== current)
      this.changed(link);
    link.geometry = current;
  }
  remember(s: Session, link: WindowLink) {
    this.frames.set(s, link);
  }
  private forget(id: string, link: WindowLink) {
    this.changed(link);
    this.links.delete(id);
    if (!Array.from(this.links.values()).some((l) => l.key === link.key))
      this.chains.delete(link.key);
  }
  observe(instance: string, windows: Target[]) {
    const live = new Set(windows.map((w) => this.ref(instance, w)));
    for (const [id, l] of this.links)
      if (l.instance === instance && !live.has(id)) this.forget(id, l);
  }
  sweep(live: Map<string, Session>) {
    const owners = new Map<string, Set<string>>();
    for (const s of live.values()) {
      if (!s.target) continue;
      const key = this.links.get(this.ref(s.executor ?? "", s.target))?.key;
      if (!key) continue;
      const set = owners.get(key) ?? new Set<string>();
      set.add(s.owner);
      owners.set(key, set);
    }
    for (const [key, c] of this.chains)
      if (c.until <= this.now() || !owners.get(key)?.has(c.owner))
        this.chains.delete(key);
    for (const [s] of this.frames)
      if (live.get(s.id) !== s || !s.frame) this.frames.delete(s);
  }
}
