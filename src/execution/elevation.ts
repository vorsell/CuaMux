import { cfg, audit } from "../backend.ts";
import {
  assert,
  type Obj,
  type Session,
  type Target,
  type Registry,
  type Scope,
} from "../core.ts";
import type { NativeWindows } from "../wait.ts";
import type { Results } from "../results.ts";
import { sameActor, type Caller } from "../manager/control.ts";
import { type Requests, type Ticket } from "../manager/requests.ts";
import { ExecutionRouter, type Executor } from "./router.ts";
import { ElevatedBackend } from "./elevated.ts";
import { Budget } from "./budget.ts";

type Grant = {
  ticket: Ticket;
  budget: Budget;
  original: Target;
  normal: string;
  high: Executor;
  scope: Scope;
};
type Reservation = {
  actor: Caller;
  session?: string;
  since: number;
  last: number;
};
export class Elevation {
  readonly high: ExecutionRouter;
  onHotkeyHost?: (
    host: import("../manager/hotkey-listener.ts").ElevatedListener,
  ) => void;
  private approved(exec: Executor) {
    const backend = exec.backend;
    if (backend instanceof ElevatedBackend && backend.hotkey)
      this.onHotkeyHost?.(backend.hotkey);
  }
  private normal: ExecutionRouter;
  private sessions: Registry;
  private requests: Requests;
  private results: Results;
  private grants = new Map<string, Grant>();
  private reservation?: Reservation;
  private activating?: Ticket;
  private stopping = false;
  private inFlight = 0;
  private starter?: Caller;
  private booting = false;
  private singleBudget?: Budget;
  constructor(
    normal: ExecutionRouter,
    sessions: Registry,
    requests: Requests,
    results: Results,
    native?: NativeWindows,
    high?: ExecutionRouter,
  ) {
    this.normal = normal;
    this.sessions = sessions;
    this.requests = requests;
    this.results = results;
    this.high =
      high ??
      new ExecutionRouter(
        sessions.items,
        native,
        (exit) => new ElevatedBackend(exit),
        audit,
        normal,
      );
  }
  get single() {
    return !!this.starter;
  }
  get primary() {
    return this.single ? this.high : this.normal;
  }
  get busy() {
    return (
      this.high.busy || !!this.activating || this.booting || this.inFlight > 0
    );
  }
  status() {
    const r = this.reservation;
    const h = this.high.status();
    return {
      mode: this.single ? "single" : r ? "dual" : "normal",
      state: h.backend.state,
      port: this.high.live ? h.backend.port : undefined,
      pid: h.spacesdPid,
      executor: h.privilege.executor,
      lifetime: cfg.elevation.lifetime,
      reuse: cfg.elevation.reuse,
      grants: this.grants.size,
      since: r?.since,
      lastActivity: r?.last,
      lastError: h.backend.lastError,
      restartRequired: this.single && !this.high.live && !this.booting,
    };
  }
  guard(c: Caller, q: Obj) {
    if (!this.starter || q.action === "status") return;
    assert(sameActor(this.starter, c), "ELEVATED_CLIENT_DENIED");
    assert(q.action !== "launch", "ELEVATED_LAUNCH_DENIED");
    assert(!this.booting, "ELEVATION_BUSY");
    if (
      ![
        "stop",
        "sessions",
        "history",
        "release",
        "release-many",
        "control",
      ].includes(String(q.action))
    )
      assert(this.high.live && !this.stopping, "RESTART_REQUIRED");
  }
  async start(c: Caller, signal: AbortSignal) {
    const p = cfg.elevation;
    assert(p.enabled && p.allowAtStartup, "STARTUP_ELEVATION_DISABLED");
    assert(
      !this.busy &&
        !this.normal.live &&
        !this.normal.busy &&
        !this.sessions.items.size,
      "NORMAL_INSTANCE_RUNNING",
    );
    this.booting = true;
    this.starter = c;
    try {
      const exec = await this.high.wake(
        Date.now() + cfg.requests.timeoutSeconds * 1000,
      );
      this.high.check(exec);
      assert(!signal.aborted, "CLIENT_DISCONNECTED");
      assert(exec.backend.level?.level === "high", "HIGH_UNVERIFIED");
      this.reservation = { actor: c, since: Date.now(), last: Date.now() };
      this.singleBudget = new Budget(["read", "input", "window"], () =>
        this.touch(),
      );
      this.approved(exec);
    } catch (e) {
      this.starter = undefined;
      this.high.retire("START_FAILED");
      throw e;
    } finally {
      this.booting = false;
    }
  }
  touch() {
    if (this.reservation) this.reservation.last = Date.now();
  }
  private canReuse(c: Caller, s: Session) {
    const r = this.reservation,
      p = cfg.elevation;
    return (
      !r ||
      p.reuse === "manager" ||
      (sameActor(r.actor, c) && (p.reuse === "owner" || r.session === s.id))
    );
  }
  validate(c: Caller, s: Session) {
    assert(!this.single, "ALREADY_ELEVATED");
    assert(
      cfg.elevation.enabled && cfg.elevation.allowAtRuntime,
      "RUNTIME_ELEVATION_DISABLED",
    );
    assert(!this.stopping, "ELEVATION_STOPPING");
    assert(!this.grants.has(s.id), "ALREADY_ELEVATED");
    assert(this.canReuse(c, s), "ELEVATION_SCOPE_BUSY");
    assert(this.sessions.items.get(s.id) === s && s.target, "SESSION_EXPIRED");
    assert(![...s.leases.values()].some((l) => l.busy), "SESSION_BUSY");
    return this.normal.selected(s);
  }
  async activate(t: Ticket, check: () => void) {
    assert(!this.activating, "ELEVATION_BUSY");
    const s = t.session!,
      original = t.target!;
    const prior = this.validate(t.caller, s);
    this.activating = t;
    const fresh = () => {
      check();
      this.sessions.sweep();
      assert(this.validate(t.caller, s) === prior, "TARGET_CHANGED");
    };
    try {
      const identity = await prior.desktop.verifiedIdentity(
        original,
        t.expires,
      );
      fresh();
      // No session, foreground or window lock spans UAC. Never relaunch for
      // an application that was approved for reuse of an existing helper.
      assert(t.needsUac || this.high.live, "ELEVATION_EXPIRED");
      const exec = await this.high.wake(t.expires);
      fresh();
      assert(exec.backend.level?.level === "high", "HIGH_UNVERIFIED");
      const desktop = exec.desktop;
      const windows = await desktop.windows(t.expires, { pid: original.pid });
      const matches = windows
        .map((w) => desktop.bind(windows, { windowId: w.id, pid: w.pid }))
        .filter((target) => desktop.identity(target) === identity);
      assert(matches.length === 1, "WINDOW_MAPPING_AMBIGUOUS");
      const target = matches[0];
      assert(
        (await desktop.verifiedIdentity(target, t.expires)) === identity,
        "TARGET_CHANGED",
      );
      assert(
        (await prior.desktop.verifiedIdentity(original, t.expires)) ===
          identity,
        "TARGET_CHANGED",
      );
      fresh();
      this.high.check(exec);
      desktop.checkAccess(target, s.owner);
      prior.desktop.ax?.discard(s);
      s.frame = undefined;
      s.target = target;
      s.executor = exec.id;
      this.reservation ??= {
        actor: t.caller,
        session: s.id,
        since: Date.now(),
        last: Date.now(),
      };
      this.touch();
      const budget = new Budget(
        t.abilities,
        () => this.touch(),
        t.limit,
        t.seconds,
      );
      this.grants.set(s.id, {
        ticket: t,
        original,
        normal: prior.id,
        high: exec,
        budget,
        scope: { owner: s.owner, context: "!" + t.id },
      });
      this.approved(exec);
    } catch (e) {
      if (!this.reservation) this.high.retire("ACTIVATION_FAILED");
      throw e;
    } finally {
      this.activating = undefined;
    }
  }
  get(s: Session, c: Caller) {
    const g = this.grants.get(s.id);
    if (g) assert(sameActor(g.ticket.caller, c), "ELEVATED_CLIENT_DENIED");
    return g;
  }
  grantStatus(s: Session, c: Caller) {
    const g = this.get(s, c);
    return g
      ? {
          elevated: true,
          requestId: g.ticket.id,
          abilities: g.ticket.abilities,
          used: g.budget.used,
          maxOperations: g.budget.limit,
          expires: g.budget.expires,
          privilege: g.high.desktop.privilege(s.target),
        }
      : { elevated: this.single };
  }
  resultScope(c: Caller): Scope {
    for (const g of this.grants.values()) {
      const a = g.ticket.caller;
      if (c.context === a.context && sameActor(a, c)) return g.scope;
    }
    return { owner: c.owner, context: c.context };
  }
  async execute(
    s: Session,
    c: Caller,
    q: Obj,
    end: number,
    signal: AbortSignal,
  ) {
    const g = this.get(s, c);
    if (!g) {
      const exec = this.primary.selected(s);
      if (!this.single) return exec.desktop.execute(s, q, end, signal);
      this.touch();
      this.inFlight++;
      try {
        const budget = this.singleBudget!;
        const data = await exec.desktop.execute(
          s,
          q,
          end,
          AbortSignal.any([signal, budget.cancel.signal]),
          budget,
        );
        budget.check();
        return data;
      } finally {
        this.inFlight--;
        this.finishStop();
      }
    }
    const exec = this.high.selected(s);
    this.inFlight++;
    try {
      g.budget.check();
      const result = await exec.desktop.execute(
        s,
        q,
        end,
        AbortSignal.any([signal, g.budget.cancel.signal]),
        g.budget,
      );
      g.budget.check();
      this.high.check(exec);
      return result;
    } finally {
      this.inFlight--;
      if (g.budget.cancel.signal.aborted) {
        exec.desktop.ax?.discard(s);
        s.frame = undefined;
      }
      this.finishStop();
    }
  }
  revoke(s: Session, code = "REVOKED") {
    const g = this.grants.get(s.id);
    if (!g) return false;
    this.grants.delete(s.id);
    g.budget.cancel.abort();
    this.results.purge(g.scope);
    g.high.desktop.ax?.discard(s);
    s.frame = undefined;
    const previous = this.normal.live?.id === g.normal;
    s.target = previous ? g.original : undefined;
    s.executor = previous ? g.normal : undefined;
    this.requests.revoke(g.ticket, code);
    return true;
  }
  private finishStop() {
    if (!this.stopping || this.inFlight) return;
    this.high.retire("ELEVATION_SHUTDOWN");
    this.reservation = undefined;
    this.stopping = false;
  }
  revokeAll(stop: boolean, code = "REVOKED") {
    const count = this.grants.size;
    this.requests.cancelElevations();
    for (const g of this.grants.values()) this.revoke(g.ticket.session!, code);
    if (stop) {
      this.singleBudget?.cancel.abort();
      this.stopping = true;
      this.finishStop();
    }
    return { revoked: count, shutdown: stop, draining: this.stopping };
  }
  sweep() {
    this.high.sweep();
    const now = Date.now(),
      r = this.reservation,
      p = cfg.elevation;
    if (r && !this.high.live) this.revokeAll(true, "HIGH_EXITED");
    else if (
      r &&
      p.lifetime === "timed" &&
      (now - r.since >= p.maxSeconds * 1000 ||
        (!this.inFlight && now - r.last >= p.idleSeconds * 1000))
    )
      this.revokeAll(true, "ELEVATION_EXPIRED");
    for (const g of this.grants.values()) {
      const s = g.ticket.session!;
      if (this.sessions.items.get(s.id) !== s || g.budget.expired)
        this.revoke(s, "EXPIRED");
    }
    this.finishStop();
  }
  close() {
    this.revokeAll(true, "MANAGER_EXIT");
    this.high.close();
  }
}
