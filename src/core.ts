import { randomBytes, randomUUID, timingSafeEqual } from "node:crypto";

export type Obj = Record<string, unknown>;
export class Fault extends Error {
  code: string;
  details?: unknown;
  constructor(code: string, details?: unknown) {
    super(code);
    this.code = code;
    this.details = details;
  }
}
export function assert(ok: unknown, code: string): asserts ok {
  if (!ok) throw new Fault(code);
}
export function obj(v: unknown): Obj {
  assert(v && typeof v === "object" && !Array.isArray(v), "EXPECTED_OBJECT");
  return v as Obj;
}
export function int(v: unknown, min = 0, max = 100000) {
  assert(
    typeof v === "number" && Number.isSafeInteger(v) && v >= min && v <= max,
    "BAD_NUMBER",
  );
  return v;
}
export function str(v: unknown, max = 200) {
  assert(
    typeof v === "string" &&
      v.length > 0 &&
      v.length <= max &&
      !v.includes("\0"),
    "BAD_STRING",
  );
  return v;
}
export function secret() {
  return randomBytes(32).toString("hex");
}
export function matches(a: string, b: unknown) {
  if (typeof b !== "string" || b.length !== a.length) return false;
  const bytes = Buffer.from(b);
  return bytes.length === a.length && timingSafeEqual(Buffer.from(a), bytes);
}
export type Lease = {
  id: string;
  token: string;
  expires: number;
  busy: boolean;
  ttlMs: number;
};
export type Rect = { x: number; y: number; width: number; height: number };
export type Target = { pid: number; id: string; epoch: string; app: string };
export type Frame = {
  id: string;
  rect: Rect;
  w: number;
  h: number;
  geometry: string;
  target: string;
  at: number;
};
export type Scope = { owner: string; context: string };
export type Session = Scope & {
  id: string;
  leases: Map<string, Lease>;
  target?: Target;
  executor?: string; // Private execution generation, never accepted from the wire.
  frame?: Frame;
  quality: number;
  maxDimension: number;
};
export class Registry {
  instance = randomUUID();
  items = new Map<string, Session>();
  ttl: number;
  clock: () => number;
  constructor(ttl: number, clock: () => number = Date.now) {
    this.ttl = ttl;
    this.clock = clock;
  }
  acquire(
    defaults: Scope &
      Pick<Session, "target" | "quality" | "maxDimension"> & {
        leaseSeconds?: number;
      },
  ) {
    this.sweep();
    for (const existing of this.items.values()) {
      assert(
        existing.owner !== defaults.owner ||
          existing.context !== defaults.context,
        "CONTEXT_IN_USE",
      );
    }
    const ttlMs =
      defaults.leaseSeconds === undefined
        ? this.ttl
        : int(defaults.leaseSeconds, 1, 86400) * 1000;
    const l = {
      id: randomUUID(),
      token: secret(),
      ttlMs,
      expires: this.clock() + ttlMs,
      busy: false,
    };
    const s: Session = {
      ...defaults,
      id: randomUUID(),
      leases: new Map([[l.id, l]]),
    };
    this.items.set(s.id, s);
    return {
      session: s.id,
      owner: s.owner,
      context: s.context,
      instance: this.instance,
      lease: l.id,
      token: l.token,
      expires: l.expires,
      leaseSeconds: l.ttlMs / 1000,
      target: s.target,
    };
  }
  sweep() {
    for (const [id, s] of this.items) {
      for (const [k, l] of s.leases)
        if (!l.busy && l.expires <= this.clock()) s.leases.delete(k);
      if (!s.leases.size) this.items.delete(id);
    }
  }
  list(owner?: string) {
    this.sweep();
    return [...this.items.values()]
      .filter((s) => owner === undefined || owner === s.owner)
      .map((s) => ({
        session: s.id,
        owner: s.owner.slice(0, 24),
        context: s.context,
        target: s.target,
        leases: s.leases.size,
        expires: [...s.leases.values()][0]?.expires,
        leaseSeconds: [...s.leases.values()][0].ttlMs / 1000,
        busy: [...s.leases.values()].some((l) => l.busy),
      }));
  }
  authorized(q: Obj, allowBusy = false) {
    this.sweep();
    const s = this.items.get(str(q.session));
    assert(s && q.instance === this.instance, "SESSION_EXPIRED");
    assert(q.owner === s.owner && q.context === s.context, "SCOPE_MISMATCH");
    const l = s.leases.get(str(q.lease));
    assert(l && matches(l.token, q.token), "INVALID_LEASE");
    assert(allowBusy || !l.busy, "SESSION_BUSY");
    return { s, l };
  }
  private drop(s: Session, l: Lease) {
    s.leases.delete(l.id);
    if (!s.leases.size) this.items.delete(s.id);
  }
  releaseMany(owner: string, credentials: Obj[]) {
    // Validate the full set before dropping any leases. An owner name is not a capability.
    const valid = credentials.map((q) => this.authorized({ ...q, owner }));
    for (const { s, l } of valid) this.drop(s, l);
    return valid.map(({ s }) => s.id);
  }
  async use<T>(
    q: Obj,
    fn: (s: Session, lease: Lease) => Promise<T>,
    release = false,
  ) {
    const { s, l } = this.authorized(q);
    l.busy = true;
    try {
      const result = await fn(s, l);
      if (release) {
        this.drop(s, l);
      } else l.expires = this.clock() + l.ttlMs;
      return result;
    } finally {
      l.busy = false;
    }
  }
}
export class Locks {
  held = new Map<string, Scope | undefined>();
  async run<T>(keys: string[], fn: () => Promise<T>, scope?: Scope) {
    for (const k of keys) {
      if (!this.held.has(k)) continue;
      const holder = this.held.get(k);
      throw new Fault(
        "TARGET_BUSY",
        holder
          ? { owner: holder.owner.slice(0, 24), context: holder.context }
          : undefined,
      );
    }
    for (const k of keys) this.held.set(k, scope);
    try {
      return await fn();
    } finally {
      for (const k of keys) this.held.delete(k);
    }
  }
}
