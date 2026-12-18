import { audit, cfg } from "../backend.ts";
import {
  assert,
  Fault,
  str,
  type Registry,
  type Obj,
  type Session,
} from "../core.ts";
import type { Permissions, Access } from "./permissions.ts";
import type { Lease } from "../core.ts";
import type { Budget } from "../execution/budget.ts";
import type { Caller } from "./control.ts";
import { RunGate } from "./stop.ts";
import { Schedules } from "./schedule.ts";
import { TaskQueue } from "./queue.ts";
import { Hotkey } from "./hotkey.ts";
import { requestSeconds } from "../wait.ts";
import { validateOutput } from "../output.ts";
import { probeMode } from "../probe-manager.ts";

const management = ["pause", "resume", "emergency", "schedule"];
const passive = [
  "hello",
  "status",
  "history",
  "result",
  "heartbeat",
  "sessions",
  "stop",
  "control",
  "release",
  "release-many",
  "request",
  "elevate",
  "task",
  "gui",
  "manage",
];
export class Operations {
  readonly gate = new RunGate(cfg);
  readonly queue = new TaskQueue(cfg.queue, this.gate, audit);
  readonly schedules = new Schedules();
  readonly key: Hotkey;
  private permissions: Permissions;
  private sessions: Registry;
  private shutdown: (reason: string) => void;
  private ending = false;
  private highRunning = 0;
  protect?: (pid: number, input: boolean, foreground: boolean) => void;
  constructor(
    sessions: Registry,
    permissions: Permissions,
    shutdown: (reason: string) => void,
    native?: import("../wait.ts").NativeWindows,
  ) {
    this.key = new Hotkey(cfg.emergencyStop, native);
    this.sessions = sessions;
    this.permissions = permissions;
    this.shutdown = shutdown;
  }
  start() {
    void this.key.start(
      () => {
        if (!this.ending) this.manage({ action: "emergency" });
      },
      (code) => audit({ action: "hotkey", code }),
    );
  }
  close() {
    this.key.close();
    this.queue.cancelAll("MANAGER_EXIT");
  }
  get retain() {
    return (
      this.gate.stopped ||
      this.schedules.any ||
      this.ending ||
      this.queue.pending ||
      !!this.gate.active
    );
  }
  status(emergencyStop = this.key.status()) {
    return {
      execution: this.gate.status(),
      queue: this.queue.status(),
      emergencyStop,
      schedules: this.schedules.status(),
      shuttingDown: this.ending,
    };
  }
  manage(q: Obj, c?: Caller) {
    if (c) this.permissions.control.require(c);
    assert(!this.ending, "STOPPING");
    const action = str(q.action, 32);
    audit({
      action: "operation-control",
      operation: action,
      owner: c?.owner.slice(0, 24),
    });
    switch (action) {
      case "pause":
        this.gate.pause(q.policy, q.drain === true);
        if (!this.gate.draining) this.queue.holdInput();
        break;
      case "resume":
        this.gate.resume();
        if (q.includeInput === true) this.queue.allowInput();
        break;
      case "emergency":
        this.gate.halt();
        this.queue.cancelAll("EMERGENCY_STOPPED");
        this.permissions.requests.cancelElevations();
        break;
      case "schedule":
        if (q.elevated) {
          assert(
            !this.permissions.managerHigh && !this.permissions.elevation.single,
            "RESTART_REQUIRED",
          );
          assert(
            q.cancel || this.permissions.elevation.high.live,
            "NO_ELEVATED_BACKEND",
          );
        }
        return this.schedules.set(
          q,
          q.elevated
            ? this.permissions.elevation.status().grants
            : this.sessions.items.size,
        );
      default:
        throw new Fault("BAD_CONTROL_ACTION");
    }
    return this.status();
  }
  stopWhenSafe() {
    if (this.ending) return;
    this.ending = true;
    this.gate.halt();
    this.queue.cancelAll("MANAGER_EXIT");
    this.permissions.requests.cancelElevations();
  }
  private checkSchedules() {
    if (!this.schedules.any) return;
    const high = this.permissions.elevation;

    for (const due of this.schedules.due(
      this.sessions.items.size,
      high.status().grants,
      this.gate.active > 0,
      this.highRunning > 0,
    )) {
      audit({ action: "schedule-due", target: due });
      if (due === "manager") this.stopWhenSafe();
      else high.revokeAll(true, "SCHEDULED_SHUTDOWN");
    }
  }
  maintain() {
    this.gate.sweep(this.sessions.items);
    this.checkSchedules();
    if (this.ending) {
      if (!this.gate.active) {
        this.permissions.elevation.revokeAll(true, "MANAGER_EXIT");
        this.sessions.items.clear();
        this.shutdown("PLANNED_STOP");
      }
      return;
    }
    this.queue.pump();
  }
  session(s: Session, op: string) {
    if (op === "pause") {
      this.gate.session(s.id, true);
      this.queue.holdInput(s.id);
    } else if (op === "resume") this.gate.session(s.id, false);
    else if (op === "renew") {
      for (const l of s.leases.values()) l.expires = Date.now() + l.ttlMs;
    } else if (op === "release") {
      assert(
        !Array.from(s.leases.values()).some((l) => l.busy),
        "SESSION_BUSY",
      );
      this.queue.cancelAll("SESSION_RELEASED", s);
      this.permissions.requests.cancelElevations(s);
      this.permissions.elevation.revoke(s);
      this.sessions.items.delete(s.id);
    } else throw new Fault("BAD_SESSION_ACTION");
    return { session: s.id, operation: op };
  }
  private scope(s: Session, l: Lease, budget?: Budget) {
    return () =>
      this.sessions.items.get(s.id) === s &&
      s.leases.get(l.id) === l &&
      (l.busy || l.expires > Date.now()) &&
      (!budget || (!budget.cancel.signal.aborted && !budget.expired));
  }
  async dispatch(
    q: Obj,
    access: Access,
    outer: AbortSignal,
    run: (q: Obj, signal: AbortSignal, access: Access) => Promise<unknown>,
  ) {
    this.checkSchedules();
    const a = str(q.action, 32),
      c = access.caller;
    assert(
      !this.ending || ["status", "task", "release", "release-many"].includes(a),
      "STOPPING",
    );
    assert(
      q.queueTtlSeconds === undefined || q.queue === true,
      "QUEUE_REQUIRED",
    );
    if (q.queue !== undefined)
      assert(
        q.queue === true &&
          !passive.includes(a) &&
          !management.includes(a) &&
          !["start", "windows", "wake", "acquire", "launch", "target"].includes(
            a,
          ),
        "BAD_QUEUE_ACTION",
      );
    if (
      a !== "hello" &&
      (passive.includes(a) || management.includes(a) || q.queue)
    )
      this.permissions.guard(c, q);
    if (management.includes(a)) return this.manage(q, c);
    if (a === "task") return this.queue.query(q, c);
    if (a === "manage") {
      const id = str(q.session);
      this.permissions.control.require(c, "sessions", id);
      const s = this.sessions.items.get(id);
      assert(s, "SESSION_EXPIRED");
      return this.session(s, str(q.op));
    }
    if (passive.includes(a)) {
      if (
        (a === "request" || a === "elevate") &&
        (q.op === "create" || q.op === "confirm" || !q.op)
      )
        assert(
          (!this.gate.emergency && !this.ending) ||
            (a === "request" &&
              (q.op === "confirm"
                ? this.permissions.requests.tickets.some(
                    (t) => t.id === q.requestId && t.kind === "control",
                  )
                : q.type === "control")),
          "EMERGENCY_STOPPED",
        );
      return run(q, outer, access);
    }
    const elevation = this.permissions.elevation;
    const execute = async (
      request: Obj,
      signal: AbortSignal,
      queued = false,
    ) => {
      this.permissions.guard(c, request);
      const s =
        typeof request.session === "string"
          ? this.sessions.items.get(request.session)
          : undefined;
      const isHigh = elevation.single || !!(s && elevation.get(s, c));
      return this.gate.run(
        request,
        signal,
        async (inner) => {
          if (isHigh) this.highRunning++;
          this.schedules.activity(isHigh);
          const finish = queued
            ? this.permissions.control.track(c, request)
            : undefined;
          let ok = false;
          try {
            const data = await run(request, inner, access);
            ok = true;
            return data;
          } finally {
            finish?.(ok);
            if (isHigh) this.highRunning--;
            this.schedules.activity(isHigh);
          }
        },
        this.protect,
        queued,
      );
    };
    if (!q.queue) return execute(q, outer);
    requestSeconds(q, cfg);
    probeMode(q);
    validateOutput(q);
    const { s, l } = this.sessions.authorized(q, true);
    const grant = elevation.get(s, c);
    const desktop = (grant ? elevation.high : elevation.primary).selected(
      s,
    ).desktop;
    const copy = { ...q };
    delete copy.queue;
    delete copy.queueTtlSeconds;
    delete copy.output;
    const receipt = this.queue.submit(q, c, s, desktop, {
      valid: this.scope(s, l, grant?.budget),
      run: (signal) => execute(copy, signal, true),
    });
    return receipt;
  }
}
