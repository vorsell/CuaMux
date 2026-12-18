import { cfg, audit } from "../backend.ts";
import {
  assert,
  Fault,
  matches,
  type Obj,
  type Registry,
  int,
  str,
  type Session,
} from "../core.ts";
import { Control, sameActor, type Caller, type Role } from "./control.ts";
import { Requests, describeTicket, type Ticket } from "./requests.ts";
import { Elevation } from "../execution/elevation.ts";
import type { ExecutionRouter } from "../execution/router.ts";
import type { Results } from "../results.ts";
import type { NativeWindows } from "../wait.ts";

export type Access = { caller: Caller; capability?: string };
export class Permissions {
  readonly requests = new Requests(cfg.requests, audit);
  readonly control: Control;
  readonly elevation: Elevation;
  readonly managerHigh: boolean;
  private sessions: Registry;
  private claim = process.env.TCM_BOOT_CLAIM;
  private starter?: Caller;
  private allowStart = false;
  private delegation?: Ticket;
  private pendingKey?: { id: string; key: string };
  private nextRole(q: Obj) {
    assert(
      q.role === "read" || q.role === "sessions" || q.role === "runtime",
      "BAD_ROLE",
    );
    const limit = q.limit ? str(q.limit) : undefined;
    assert(!limit || this.sessions.items.has(limit), "SESSION_EXPIRED");
    return { role: q.role as Role, limit };
  }
  reclaim() {
    this.control.reclaim();
    this.pendingKey = undefined;
    this.sweep();
  }
  async review(q: Obj) {
    if (q.op === "reclaim") {
      this.reclaim();
      return;
    }
    if (q.op === "restrict") {
      const policy = this.nextRole(q);
      this.control.restrict(policy.role, policy.limit);
      return;
    }
    const t = this.requests.tickets.find((x) => x.id === q.id);
    assert(t, "REQUEST_NOT_FOUND");
    if (q.op === "deny") {
      this.requests.cancel(t, true);
      return;
    }
    if (q.op === "revoke") {
      assert(t.state === "active", "REQUEST_CLOSED");
      if (t.kind === "control") this.reclaim();
      else this.elevation.revoke(t.session!);
      return;
    }
    assert(q.op === "approve" && t.state === "pending", "REQUEST_CLOSED");
    const grant = this.nextRole(q);
    if (t.kind === "elevation") {
      const seconds = q.seconds
        ? int(q.seconds, 1, t.seconds ?? 86400)
        : t.seconds;
      const limit = q.operations
        ? int(q.operations, 1, t.limit ?? 100000)
        : t.limit;
      t.seconds = seconds;
      t.limit = limit;
      t.abilities = t.abilities.filter((a) => a === "read" || q[a] === true);
    }
    const access: Access = { caller: t.caller };
    await this.confirm(t, access, new AbortController().signal, grant);
    if (access.capability)
      this.pendingKey = { id: t.id, key: access.capability };
  }
  constructor(
    sessions: Registry,
    router: ExecutionRouter,
    results: Results,
    native?: NativeWindows,
  ) {
    delete process.env.TCM_BOOT_CLAIM;
    this.sessions = sessions;
    this.requests.dialog =
      cfg.requests.confirmation === "dialog" ||
      (cfg.gui.enabled && cfg.requests.confirmation === "auto");
    this.control = new Control(cfg.management, sessions.items);
    this.elevation = new Elevation(
      router,
      sessions,
      this.requests,
      results,
      native,
    );
    this.managerHigh = (native?.processLevel?.(process.pid).rid ?? 0) >= 12288;
  }
  private issue(
    access: Access,
    s?: Session,
    t?: Ticket,
    grant?: { role: Role; limit?: string },
  ) {
    access.capability = this.control.issue(
      access.caller,
      s?.id,
      undefined,
      grant,
    );
    this.pendingKey = undefined;
    if (this.delegation)
      this.requests.revoke(this.delegation, "CONTROL_TRANSFERRED");
    this.delegation = t;
    audit({
      action: "control-issued",
      owner: access.caller.owner.slice(0, 24),
    });
  }
  hello(q: Obj, access: Access) {
    const c = access.caller;
    assert(
      this.claim &&
        matches(this.claim, q.claim) &&
        c.peer === process.ppid &&
        c.actor,
      "STARTER_UNVERIFIED",
    );
    this.claim = undefined;
    this.starter = c;
    this.allowStart = q.starter === "start";
    if (
      !this.requests.dialog &&
      cfg.management.enabled &&
      cfg.management.autoAssign &&
      cfg.management.lifetime !== "session" &&
      ["start", "acquire", "windows"].includes(String(q.starter))
    )
      this.issue(access);
    return { verified: true };
  }
  onAcquired(access: Access, id: string) {
    if (
      !this.starterForLeaseUsed &&
      cfg.management.lifetime === "session" &&
      !this.requests.dialog &&
      cfg.management.enabled &&
      cfg.management.autoAssign &&
      this.starter &&
      sameActor(this.starter, access.caller) &&
      !this.control.status(access.caller).holder &&
      access.caller.peer
    ) {
      this.issue(access, this.sessions.items.get(id));
      this.starterForLeaseUsed = true;
    }
  }
  private starterForLeaseUsed = false;
  guard(c: Caller, q: Obj) {
    if (
      q.action === "gui" &&
      q.op !== "show" &&
      !(this.starter && sameActor(this.starter, c))
    )
      this.control.require(c);
    if (
      q.action === "stop" &&
      this.requests.dialog &&
      !(this.starter && sameActor(this.starter, c))
    )
      this.control.require(c);
    if (this.managerHigh && q.action !== "status") {
      assert(
        this.starter && sameActor(this.starter, c),
        "ELEVATED_CLIENT_DENIED",
      );
      assert(q.action !== "launch", "ELEVATED_LAUNCH_DENIED");
    }
    this.elevation.guard(c, q);
    if ((q.action === "history" || q.action === "sessions") && q.all)
      this.control.require(
        c,
        "read",
        typeof q.session === "string" ? q.session : undefined,
      );
    if (q.action === "stop" && this.control.status(c).holder)
      this.control.require(c);
    if (q.action === "stop" && !cfg.management.enabled)
      assert(this.starter && sameActor(this.starter, c), "CONTROL_DISABLED");
    if (q.action === "release-many" && Array.isArray(q.credentials)) {
      for (const entry of q.credentials) {
        const id = (entry as Obj | null)?.session;
        if (typeof id === "string") {
          const s = this.sessions.items.get(id);
          if (s) this.elevation.get(s, c);
        }
      }
    }
    if (q.elevated !== undefined)
      assert(
        ["start", "schedule"].includes(String(q.action)) &&
          typeof q.elevated === "boolean",
        "BAD_ELEVATION_ACTION",
      );
    if (
      this.allowStart &&
      ["windows", "acquire", "wake"].includes(String(q.action))
    )
      this.allowStart = false;
  }
  async start(c: Caller, q: Obj, signal: AbortSignal) {
    const primary = this.elevation;
    if (primary.single) {
      assert(primary.high.live, "RESTART_REQUIRED");
      return true;
    }
    const own = !!(
      this.allowStart &&
      this.starter &&
      sameActor(this.starter, c)
    );
    this.allowStart = false;
    if (this.managerHigh) return false;
    if (!q.elevated && !(own && cfg.elevation.elevateOnStartup)) return false;
    assert(own && c.peer, "NORMAL_INSTANCE_RUNNING");
    await primary.start(c, signal);
    return true;
  }
  sweep() {
    this.requests.sweep();
    this.control.sweep();
    this.elevation.sweep();
    if (
      this.delegation &&
      !this.control.status(this.delegation.caller).holder
    ) {
      this.requests.revoke(this.delegation, "CONTROL_ENDED");
      this.delegation = undefined;
    }
  }
  describe(t: Ticket) {
    return {
      ...describeTicket(t),
      ...(t.state === "active" && t.kind === "elevation"
        ? this.elevation.grantStatus(t.session!, t.caller)
        : {}),
    };
  }
  private async confirm(
    t: Ticket,
    access: Access,
    signal: AbortSignal,
    grant?: { role: Role; limit?: string },
  ) {
    assert(sameActor(t.caller, access.caller), "REQUEST_NOT_FOUND");
    await this.requests.activate(
      t,
      async (validate) => {
        const check = () => {
          assert(!signal.aborted, "CLIENT_DISCONNECTED");
          validate();
        };
        check();
        if (t.kind === "control") {
          if (t.session)
            assert(
              this.sessions.items.get(t.session.id) === t.session,
              "SESSION_EXPIRED",
            );
          this.issue(access, t.session, t, grant);
        } else await this.elevation.activate(t, check);
      },
      !!grant,
    );
    return this.describe(t);
  }
  async handle(q: Obj, access: Access, signal: AbortSignal) {
    const c = access.caller,
      op = q.op ?? "create";
    assert(c.peer && c.actor, "CALLER_UNVERIFIED");
    if (q.action === "control") {
      if (op === "status") return this.control.status(c);
      if (op === "renew") return this.control.renew(c);
      if (op === "release") {
        this.control.release(c);
        this.sweep();
        return this.control.status(c);
      }
      assert(op === "acquire", "BAD_CONTROL_ACTION");
    } else if (q.action === "elevate") {
      if (op === "shutdown" || (op === "release" && q.all)) {
        this.control.require(c);
        assert(!this.managerHigh && !this.elevation.single, "RESTART_REQUIRED");
        return this.elevation.revokeAll(op === "shutdown");
      }
      if (op === "release" || op === "status") {
        const { s } = this.sessions.authorized(q, true);
        const status = this.elevation.grantStatus(s, c);
        if (op === "status") return status;
        assert(!this.managerHigh && !this.elevation.single, "RESTART_REQUIRED");
        this.requests.cancelElevations(s);
        return { revoked: this.elevation.revoke(s) };
      }
      assert(op === "create", "BAD_ELEVATION_ACTION");
    } else if (op !== "create") {
      const manager = this.control.allowed(c);
      if (op === "list") {
        if (q.all) this.control.require(c);
        return this.requests.list(c, q.all === true);
      }
      const t = this.requests.get(c, q.requestId, manager);
      if (op === "status") {
        if (
          t.state === "active" &&
          this.pendingKey?.id === t.id &&
          sameActor(t.caller, c)
        )
          access.capability = this.pendingKey.key;
        return this.describe(t);
      }
      if (op === "cancel" || op === "deny") {
        if (op === "deny") this.control.require(c);
        this.requests.cancel(t, op === "deny");
        return this.describe(t);
      }
      if (op === "confirm") return this.confirm(t, access, signal);
      throw new Fault("BAD_REQUEST_ACTION");
    }
    const kind =
      q.action === "control"
        ? "control"
        : q.action === "elevate"
          ? "elevation"
          : q.type;
    assert(kind === "control" || kind === "elevation", "BAD_REQUEST_TYPE");
    let s: Session | undefined;
    if (kind === "control") {
      if (!this.requests.dialog) this.control.available(c);
      else assert(cfg.management.enabled, "CONTROL_DISABLED");
      if (cfg.management.lifetime === "session")
        s = this.sessions.authorized(q).s;
    } else {
      assert(!this.managerHigh, "ALREADY_ELEVATED");
      s = this.sessions.authorized(q).s;
      this.elevation.validate(c, s);
    }
    const t = this.requests.create(
      c,
      kind,
      q,
      s,
      kind === "elevation" && !this.elevation.high.live,
    );
    if (t.mode === "direct" && t.state === "pending")
      return this.confirm(t, access, signal);
    return this.describe(t);
  }
}
