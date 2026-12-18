import { randomUUID } from "node:crypto";
import {
  assert,
  Fault,
  int,
  str,
  type Obj,
  type Session,
  type Target,
} from "../core.ts";
import { sameActor, type Caller, type RequestPolicy } from "./control.ts";

export const capabilities = ["read", "input", "window"] as const;
export type Capability = (typeof capabilities)[number];
type State =
  | "pending"
  | "approved"
  | "activating"
  | "active"
  | "denied"
  | "cancelled"
  | "expired"
  | "failed"
  | "revoked";
export type Ticket = {
  id: string;
  kind: "control" | "elevation";
  caller: Caller;
  state: State;
  created: number;
  expires: number;
  reason: string;
  session?: Session;
  target?: Target;
  abilities: Capability[];
  seconds?: number;
  limit?: number;
  needsUac: boolean;
  code?: string;
  mode: "dialog" | "twoStep" | "direct";
  changed: number;
};
const transitionable = (s: State) =>
  s === "pending" || s === "approved" || s === "activating";
export function describeTicket(t: Ticket) {
  return {
    requestId: t.id,
    type: t.kind,
    state: t.state,
    owner: t.caller.owner.slice(0, 24),
    context: t.caller.context,
    created: t.created,
    requestExpires: t.expires,
    reason: t.reason,
    session: t.session?.id,
    target: t.target
      ? { pid: t.target.pid, app: t.target.app, id: t.target.id }
      : undefined,
    abilities: t.abilities,
    durationSeconds: t.seconds,
    maxOperations: t.limit,
    needsUac: t.needsUac,
    confirmation: t.mode,
    code: t.code,
    hint:
      t.state === "pending"
        ? t.mode === "dialog"
          ? "cu gui -RequestId " + t.id
          : "cu request -Confirm -RequestId " + t.id
        : undefined,
  };
}
export class Requests {
  dialog = false;
  get tickets() {
    this.sweep();
    return [...this.all.values()];
  }
  private all = new Map<string, Ticket>();
  private policy: RequestPolicy;
  private clock: () => number;
  private log: (entry: Obj) => void;
  constructor(
    policy: RequestPolicy,
    log: (entry: Obj) => void = () => {},
    clock = Date.now,
  ) {
    this.policy = policy;
    this.clock = clock;
    this.log = log;
  }
  private set(t: Ticket, state: State, code?: string) {
    t.state = state;
    t.code = code;
    t.changed = this.clock();
    this.log({
      action: "authorization",
      type: t.kind,
      requestId: t.id,
      state,
      owner: t.caller.owner.slice(0, 24),
      code,
    });
  }
  sweep() {
    const now = this.clock();
    for (const [id, t] of this.all) {
      if (transitionable(t.state) && now >= t.expires) this.set(t, "expired");
      if (
        !transitionable(t.state) &&
        t.state !== "active" &&
        now - t.changed > 600000
      )
        this.all.delete(id);
    }
  }
  get(c: Caller, id: unknown, manage = false) {
    this.sweep();
    const t = this.all.get(str(id, 64));
    assert(t && (manage || sameActor(t.caller, c)), "REQUEST_NOT_FOUND");
    return t;
  }
  list(c: Caller, manage = false) {
    this.sweep();
    return Array.from(this.all.values())
      .filter((t) => manage || sameActor(t.caller, c))
      .map(describeTicket);
  }
  create(
    c: Caller,
    kind: Ticket["kind"],
    q: Obj,
    session?: Session,
    needsUac = false,
  ) {
    assert(c.peer && c.actor, "CALLER_UNVERIFIED");
    if (kind === "elevation") assert(session?.target, "NO_TARGET");
    this.sweep();
    const reason = q.reason === undefined ? "" : str(q.reason, 256);
    assert(!/[\u0000-\u001f\u007f]/.test(reason), "BAD_REASON");
    const abilities = q.abilities ?? (kind === "control" ? [] : ["read"]);
    assert(
      Array.isArray(abilities) &&
        abilities.every((a) => capabilities.includes(a)) &&
        (kind === "control"
          ? abilities.length === 0
          : abilities.includes("read")),
      "BAD_CAPABILITIES",
    );
    const seconds =
      q.durationSeconds === undefined
        ? undefined
        : int(q.durationSeconds, 1, 86400);
    const limit =
      q.maxOperations === undefined
        ? undefined
        : int(q.maxOperations, 1, 100000);
    if (kind === "control") assert(!seconds && !limit, "BAD_CONTROL_OPTIONS");
    const options = [...new Set<Capability>(abilities)].sort();
    for (const t of this.all.values()) {
      if (
        !sameActor(t.caller, c) ||
        t.kind !== kind ||
        !transitionable(t.state) ||
        t.session !== session
      )
        continue;
      if (t.target !== session?.target) {
        this.set(t, "cancelled", "TARGET_CHANGED");
        continue;
      }
      if (
        t.seconds !== seconds ||
        t.limit !== limit ||
        t.reason !== reason ||
        String(t.abilities) !== String(options)
      )
        throw new Fault("REQUEST_PENDING", { requestId: t.id });
      return t;
    }
    if (this.all.size >= 256) {
      const oldest = [...this.all.values()].find(
        (t) => !transitionable(t.state) && t.state !== "active",
      );
      assert(oldest, "REQUEST_CAPACITY");
      this.all.delete(oldest.id);
    }
    const now = this.clock();
    const t: Ticket = {
      id: randomUUID(),
      caller: c,
      kind,
      state: "pending",
      session,
      target: session?.target,
      reason,
      abilities: options,
      seconds,
      limit,
      created: now,
      changed: now,
      expires: now + this.policy.timeoutSeconds * 1000,
      needsUac,
      mode:
        this.policy.confirmation === "auto"
          ? this.dialog
            ? "dialog"
            : "twoStep"
          : this.policy.confirmation,
    };
    this.all.set(t.id, t);
    this.set(t, "pending");
    return t;
  }
  cancelElevations(s?: Session) {
    for (const t of this.all.values())
      if (
        t.kind === "elevation" &&
        (!s || s === t.session) &&
        transitionable(t.state)
      )
        this.cancel(t);
  }
  cancel(t: Ticket, deny = false) {
    assert(transitionable(t.state), "REQUEST_CLOSED");
    this.set(t, deny ? "denied" : "cancelled");
  }
  revoke(t: Ticket, code = "REVOKED") {
    if (t.state === "active") this.set(t, "revoked", code);
  }
  check(t: Ticket) {
    this.sweep();
    assert(
      t.state === "activating",
      t.state === "expired" ? "REQUEST_EXPIRED" : "REQUEST_CLOSED",
    );
    if (t.session) assert(t.session.target === t.target, "TARGET_CHANGED");
  }
  async activate<T>(
    t: Ticket,
    run: (check: () => void) => Promise<T>,
    trusted = false,
  ) {
    this.sweep();
    assert(
      t.state === "pending",
      t.state === "expired" ? "REQUEST_EXPIRED" : "REQUEST_CLOSED",
    );
    assert(
      trusted || t.mode !== "dialog",
      this.dialog ? "DIALOG_REQUIRED" : "DIALOG_UNAVAILABLE",
    );
    this.set(t, "approved");
    this.set(t, "activating");
    try {
      this.check(t);
      const result = await run(() => this.check(t));
      assert((t.state as State) === "activating", "REQUEST_CLOSED");
      this.set(t, "active");
      return result;
    } catch (e) {
      if (transitionable(t.state))
        this.set(
          t,
          "failed",
          e instanceof Fault ? e.code : "ACTIVATION_FAILED",
        );
      throw e;
    }
  }
}
