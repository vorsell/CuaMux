import {
  assert,
  Fault,
  int,
  matches,
  secret,
  type Obj,
  type Scope,
  type Session,
} from "../core.ts";

export type Management = {
  enabled: boolean;
  autoAssign: boolean;
  takeoverIdleSeconds: number;
  lifetime: "manager" | "timed" | "session";
  durationSeconds: number;
  renewal: "manual" | "management" | "activity";
};
export type RequestPolicy = {
  confirmation: "auto" | "twoStep" | "dialog" | "direct";
  timeoutSeconds: number;
};
export type ElevationPolicy = {
  enabled: boolean;
  allowAtStartup: boolean;
  elevateOnStartup: boolean;
  allowAtRuntime: boolean;
  lifetime: "manager" | "timed";
  reuse: "session" | "owner" | "manager";
  idleSeconds: number;
  maxSeconds: number;
  port: number;
};
export type Policy = {
  management: Management;
  requests: RequestPolicy;
  elevation: ElevationPolicy;
  port: number;
};
export function validatePolicy({
  management: m,
  requests: r,
  elevation: e,
  port,
}: Policy) {
  assert(m && r && e, "BAD_MANAGEMENT_CONFIG");
  for (const flag of [
    m.enabled,
    m.autoAssign,
    e.enabled,
    e.allowAtStartup,
    e.elevateOnStartup,
    e.allowAtRuntime,
  ])
    assert(typeof flag === "boolean", "BAD_MANAGEMENT_CONFIG");
  int(m.takeoverIdleSeconds, 0, 86400 * 30);
  int(m.durationSeconds, 1, 86400);
  int(r.timeoutSeconds, 5, 600);
  int(e.idleSeconds, 1, 86400);
  int(e.maxSeconds, 1, 86400 * 30);
  if (e.port !== 0) int(e.port, 1024, 65535);
  assert(
    ["session", "timed", "manager"].includes(m.lifetime) &&
      ["manual", "management", "activity"].includes(m.renewal),
    "BAD_CONTROL_POLICY",
  );
  assert(
    ["auto", "twoStep", "dialog", "direct"].includes(r.confirmation),
    "BAD_CONFIRMATION",
  );
  assert(
    ["manager", "timed"].includes(e.lifetime) &&
      ["session", "owner", "manager"].includes(e.reuse) &&
      e.port !== port &&
      (!e.elevateOnStartup || (e.enabled && e.allowAtStartup)),
    "BAD_ELEVATION_POLICY",
  );
}
export type Caller = Scope & { actor: string; proof?: string; peer?: number };
export function sameActor(a: Caller, b: Caller) {
  return a.owner === b.owner && matches(a.actor, b.actor);
}
export type Role = "read" | "sessions" | "runtime";
type Holder = {
  role: Role;
  limit?: string;
  caller: Caller;
  key: string;
  generation: string;
  since: number;
  last: number;
  expires?: number;
  session?: string;
  busy: number;
  lifetime: Management["lifetime"];
};
export class Control {
  private holder?: Holder;
  private policy: Management;
  private sessions: Map<string, Session>;
  private clock: () => number;
  constructor(
    policy: Management,
    sessions: Map<string, Session>,
    clock = Date.now,
  ) {
    this.policy = policy;
    this.sessions = sessions;
    this.clock = clock;
  }
  sweep() {
    const h = this.holder;
    if (
      h &&
      ((h.expires !== undefined && this.clock() >= h.expires) ||
        (h.session && !this.sessions.has(h.session)) ||
        (h.limit && !this.sessions.has(h.limit)))
    )
      this.holder = undefined;
  }
  owns(c: Caller) {
    this.sweep();
    const h = this.holder;
    return !!(h && sameActor(h.caller, c) && matches(h.key, c.proof));
  }
  status(c: Caller) {
    const mine = this.owns(c),
      h = this.holder;
    const idle = h
      ? Math.max(0, Math.floor((this.clock() - h.last) / 1000))
      : 0;
    const after = this.policy.takeoverIdleSeconds;
    const eligible = !h || (!h.busy && after > 0 && idle >= after);
    return {
      enabled: this.policy.enabled,
      mine,
      holder: h?.caller.owner.slice(0, 24),
      since: h?.since,
      session: h?.session,
      role: h?.role,
      limit: h?.limit,
      lifetime: h?.lifetime,
      expires: h?.expires,
      busy: !!h?.busy,
      idleSeconds: idle,
      canAcquire: this.policy.enabled && !mine && eligible,
      remainingSeconds: !h
        ? 0
        : after && !h.busy
          ? Math.max(0, after - idle)
          : null,
    };
  }
  available(c: Caller) {
    assert(this.policy.enabled, "CONTROL_DISABLED");
    const status = this.status(c);
    if (!status.canAcquire)
      throw new Fault(
        status.mine ? "CONTROL_ALREADY_HELD" : "CONTROL_BUSY",
        status,
      );
  }
  issue(
    c: Caller,
    session?: string,
    lifetime = this.policy.lifetime,
    delegated?: { role: Role; limit?: string },
  ) {
    assert(c.peer && c.actor, "CALLER_UNVERIFIED");
    if (!delegated) this.available(c);
    else
      assert(
        this.policy.enabled &&
          (!delegated.limit || this.sessions.has(delegated.limit)),
        "CONTROL_DISABLED",
      );
    if (lifetime === "session")
      assert(
        session && this.sessions.get(session)?.owner === c.owner,
        "CONTROL_SESSION_REQUIRED",
      );
    const now = this.clock(),
      key = secret();
    this.holder = {
      caller: c,
      role: delegated?.role ?? "runtime",
      limit: delegated?.limit,
      key,
      generation: secret(),
      since: now,
      last: now,
      busy: 0,
      lifetime,
      session: lifetime === "session" ? session : undefined,
      expires:
        lifetime === "timed"
          ? now + this.policy.durationSeconds * 1000
          : undefined,
    };
    return key;
  }
  generation(c: Caller) {
    return this.owns(c) ? this.holder?.generation : undefined;
  }
  allowed(c: Caller, role: Role = "runtime", session?: string) {
    if (!this.owns(c)) return false;
    const h = this.holder!;
    if (h.limit && session !== h.limit) return false;
    return h.role === "runtime" || role === "read" || h.role === role;
  }
  require(c: Caller, role: Role = "runtime", session?: string) {
    assert(this.allowed(c, role, session), "CONTROL_REQUIRED");
  }
  reclaim() {
    this.holder = undefined;
  }
  restrict(role: Role, limit?: string) {
    const h = this.holder;
    assert(h && (!limit || this.sessions.has(limit)), "CONTROL_REQUIRED");
    h.role = role;
    h.limit = limit;
    h.generation = secret();
  }
  release(c: Caller) {
    assert(this.owns(c), "CONTROL_REQUIRED");
    this.holder = undefined;
  }
  renew(c: Caller) {
    assert(this.owns(c), "CONTROL_REQUIRED");
    const h = this.holder!;
    h.last = this.clock();
    if (h.lifetime === "timed")
      h.expires = h.last + this.policy.durationSeconds * 1000;
    return this.status(c);
  }
  // Match the same lease on completion. A late operation cannot renew a successor.
  track(c: Caller, q: Obj) {
    const passive =
      [
        "status",
        "history",
        "sessions",
        "result",
        "heartbeat",
        "task",
        "gui",
        "hello",
        "wake",
      ].includes(String(q.action)) ||
      (["request", "control", "elevate"].includes(String(q.action)) &&
        ["status", "list"].includes(String(q.op)));
    const h = !passive && this.owns(c) ? this.holder : undefined;
    if (h) h.busy++;
    return (ok: boolean) => {
      if (!h) return;
      h.busy--;
      this.sweep();
      if (!ok || h !== this.holder) return;
      h.last = this.clock();
      if (
        this.policy.renewal === "activity" ||
        (this.policy.renewal === "management" &&
          [
            "start",
            "stop",
            "request",
            "control",
            "elevate",
            "pause",
            "resume",
            "emergency",
            "schedule",
            "manage",
          ].includes(String(q.action)))
      )
        this.renew(c);
    };
  }
}
