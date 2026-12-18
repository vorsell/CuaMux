import { randomUUID } from "node:crypto";
import {
  assert,
  Fault,
  int,
  obj,
  str,
  type Obj,
  type Session,
  type Target,
} from "../core.ts";
import { isInput, plan } from "../input.ts";
import { clicks } from "./window-access.ts";
import { sameActor, type Caller } from "./control.ts";
import type { OperationConfig, RunGate } from "./stop.ts";
import type { Desktop } from "../desktop.ts";

type State =
  | "queued"
  | "running"
  | "completed"
  | "cancelled"
  | "expired"
  | "failed"
  | "unknown";
type Execution = {
  valid: () => boolean;
  run: (signal: AbortSignal) => Promise<unknown>;
};
type Job = {
  id: string;
  session: Session;
  target: Target;
  executor?: string;
  caller: Caller;
  action: string;
  input: boolean;
  hold: boolean;
  state: State;
  queued: number;
  expires: number;
  start?: number;
  ended?: number;
  cancel: AbortController;
  release?: () => void;
  execute?: Execution;
  valid: () => boolean;
  ready: () => boolean;
  error?: string;
  data?: unknown;
  bytes: number;
  detail?: Obj;
  dispatched?: boolean | null;
};
// Finished jobs may keep a receipt, never the submitted request or executor.
function scopeValid(
  s: Session,
  target: Target,
  executor: string | undefined,
  valid: Execution["valid"],
) {
  return () => s.target === target && s.executor === executor && valid();
}
const busy = (j: Job) => j.state === "queued" || j.state === "running";
const summary = (j: Job) => ({
  taskId: j.id,
  action: j.action,
  session: j.session.id,
  state: j.state,
  queuedAt: j.queued,
  expires: j.expires,
  startedAt: j.start,
  endedAt: j.ended,
  input: j.input,
  needsResume: j.hold && j.state === "queued",
  dispatched: j.dispatched,
  error: j.error,
  details: j.detail,
});
export class TaskQueue {
  private jobs = new Map<string, Job>();
  private cfg: OperationConfig["queue"];
  private gate: RunGate;
  private clock: () => number;
  private log: (row: Obj) => void;
  private bytes = 0;
  constructor(
    config: OperationConfig["queue"],
    gate: RunGate,
    log: (row: Obj) => void = () => {},
    clock = Date.now,
  ) {
    this.cfg = config;
    this.gate = gate;
    this.clock = clock;
    this.log = log;
  }
  get pending() {
    return [...this.jobs.values()].some(busy);
  }
  status() {
    const rows = [...this.jobs.values()].filter(busy);
    return {
      queued: rows.filter((j) => j.state === "queued").length,
      running: rows.filter((j) => j.state === "running").length,
      awaitingInput: rows.filter((j) => j.hold).length,
      capacity: this.cfg.maxTotal,
    };
  }
  private remove(j: Job) {
    this.bytes -= j.bytes;
    j.bytes = 0;
    j.data = undefined;
    this.jobs.delete(j.id);
    j.release?.();
    j.release = undefined;
  }
  private finish(j: Job, state: State, error?: string) {
    j.state = state;
    j.ended = this.clock();
    j.error = error;
    j.execute = undefined;
    j.release?.();
    j.release = undefined;
    j.ready = () => false;
    this.log({
      action: "task",
      taskId: j.id,
      session: j.session.id,
      owner: j.caller.owner.slice(0, 24),
      state,
      code: error,
    });
  }
  private cancel(j: Job, reason: string) {
    if (j.state === "running") j.cancel.abort();
    if (j.state === "queued") this.finish(j, "cancelled", reason);
  }
  cancelAll(reason: string, session?: Session) {
    for (const j of this.jobs.values())
      if (!session || session === j.session) this.cancel(j, reason);
  }
  holdInput(session?: string) {
    for (const j of this.jobs.values())
      if (
        j.state === "queued" &&
        j.input &&
        (!session || j.session.id === session)
      )
        j.hold = true;
  }
  allowInput() {
    for (const j of this.jobs.values())
      if (!this.gate.blocked(j.session.id)) j.hold = false;
  }
  sweep() {
    const now = this.clock();
    for (const j of this.jobs.values()) {
      if (j.state === "queued" && now >= j.expires)
        this.finish(j, "expired", "QUEUE_EXPIRED");
      if (!j.valid()) {
        if (busy(j)) this.cancel(j, "TASK_SCOPE_ENDED");
        if (j.state !== "running") this.remove(j);
      } else if (
        j.ended !== undefined &&
        now >= j.ended + this.cfg.resultSeconds * 1000
      )
        this.remove(j);
    }
  }
  submit(
    q: Obj,
    c: Caller,
    s: Session,
    desktop: Desktop,
    execution: Execution,
  ) {
    this.sweep();
    this.gate.ensure(s.id, true);
    assert(s.target && c.actor, "QUEUE_REQUIRES_BOUND_CALLER");
    const batch = q.action === "run",
      raw = batch ? q.steps : [q];
    assert(
      Array.isArray(raw) && raw.length > 0 && raw.length <= 100,
      "BAD_BATCH",
    );
    const steps = raw.map((v) => obj(v));
    const actions = steps.map((step) =>
      plan(step, batch, desktop.ax?.config.maxRegexLength),
    );
    const click = actions.some((a) => clicks.has(a)),
      foreground = steps.some((step) => step.foreground);
    const input = actions.some(
      (a) =>
        isInput(a) ||
        [
          "focus",
          "close",
          "minimize",
          "maximize",
          "restore",
          "resize",
          "move-window",
        ].includes(a),
    );
    const target = s.target,
      executor = s.executor;
    if (click) desktop.checkAccess(target, s.owner);
    const checkpoint = input ? desktop.checkpoint(target) : undefined;
    if (input) assert(checkpoint, "QUEUE_TARGET_UNVERIFIED");
    const frame = steps.some((step) => step.frame !== undefined)
      ? s.frame
      : undefined;
    if (steps.some((step) => step.frame !== undefined))
      assert(
        frame &&
          steps.every(
            (step) => step.frame === undefined || step.frame === frame.id,
          ),
        "STALE_FRAME",
      );
    const active = [...this.jobs.values()].filter(busy);
    assert(
      active.length < this.cfg.maxTotal &&
        active.filter((j) => j.session === s).length < this.cfg.maxPerSession,
      "QUEUE_FULL",
    );
    const now = this.clock(),
      ttl = int(q.queueTtlSeconds ?? this.cfg.ttlSeconds, 1, 3600);
    while (this.jobs.size >= this.cfg.maxTotal * 3) {
      const victim = [...this.jobs.values()].find((j) => !busy(j));
      if (!victim) break;
      this.remove(victim);
    }
    const valid = execution.valid;
    const job: Job = {
      id: randomUUID(),
      action: str(q.action),
      caller: { owner: c.owner, context: c.context, actor: c.actor },
      session: s,
      target,
      executor,
      input,
      hold: input && this.gate.blocked(s.id),
      queued: now,
      expires: now + ttl * 1000,
      state: "queued",
      cancel: new AbortController(),
      valid: scopeValid(s, target, executor, valid),
      ready: () =>
        !Array.from(s.leases.values()).some((l) => l.busy) &&
        !desktop.occupied(target, foreground),
      execute: {
        valid: execution.valid,
        run: (signal) => {
          if (frame) assert(frame === s.frame, "STALE_FRAME");
          if (checkpoint) {
            const latest = desktop.checkpoint(target);
            assert(
              latest &&
                latest.identity === checkpoint.identity &&
                latest.bounds === checkpoint.bounds,
              "QUEUE_TARGET_CHANGED",
            );
          }
          if (click) desktop.checkAccess(target, s.owner);
          return execution.run(signal);
        },
      },
      release: click ? desktop.reserve(target, s.owner) : undefined,
      bytes: 0,
      dispatched: false,
    };
    this.jobs.set(job.id, job);
    this.log({
      action: "task",
      taskId: job.id,
      session: s.id,
      owner: s.owner.slice(0, 24),
      state: "queued",
    });
    return summary(job);
  }
  pump() {
    this.sweep();
    const earlier = new Set<string>();
    for (const j of this.jobs.values()) {
      if (j.state !== "queued") continue;
      if (earlier.has(j.session.id)) continue;
      earlier.add(j.session.id);
      if (
        j.hold ||
        (this.gate.blocked(j.session.id) && !this.gate.draining) ||
        this.gate.summary(j.session.id).paused
      )
        continue;
      try {
        if (!j.ready()) continue;
        if (this.clock() >= j.expires) {
          this.finish(j, "expired", "QUEUE_EXPIRED");
          continue;
        }
        j.state = "running";
        j.start = this.clock();
        j.dispatched = null;
        void this.dispatch(j);
      } catch (e) {
        this.finish(
          j,
          "failed",
          e instanceof Fault ? e.code : "QUEUE_PRECHECK_FAILED",
        );
      }
    }
  }
  private async dispatch(j: Job) {
    try {
      const data = await j.execute!.run(j.cancel.signal);
      assert(j.valid(), "TASK_SCOPE_ENDED");
      j.dispatched = true;
      const bytes = JSON.stringify(data ?? null).length * 2 + 512,
        limit = this.cfg.resultMiB * 1048576;
      if (bytes <= limit) {
        while (this.bytes + bytes > limit) {
          const victim = [...this.jobs.values()].find(
            (v) => !busy(v) && v.bytes,
          );
          if (!victim) break;
          this.remove(victim);
        }
        j.data = data;
        j.bytes = bytes;
        this.bytes += bytes;
      } else j.detail = { resultOmitted: true, reason: "RESULT_TOO_LARGE" };
      this.finish(j, "completed");
    } catch (e) {
      const f = e instanceof Fault ? e : undefined,
        d = f?.details as Obj | undefined;
      const unknown =
        d?.dispatched === null ||
        d?.unknown === true ||
        f?.code === "RELEASE_UNCONFIRMED";
      j.dispatched = unknown
        ? null
        : d?.dispatched === true || Number(d?.completed) > 0;
      j.detail = {
        completed: d?.completed,
        step: d?.step,
        cancelled: d?.cancelled,
        releaseUnconfirmed: d?.releaseUnconfirmed,
      };
      this.finish(
        j,
        unknown ? "unknown" : j.cancel.signal.aborted ? "cancelled" : "failed",
        f?.code ?? "TASK_FAILED",
      );
    } finally {
      if (!j.valid()) this.remove(j);
    }
  }
  query(q: Obj, c: Caller) {
    this.sweep();
    const own = (j: Job) =>
      sameActor(c, j.caller) && c.context === j.caller.context;
    if (q.op === "list")
      return [...this.jobs.values()].filter(own).map(summary);
    const j = this.jobs.get(str(q.taskId, 64));
    assert(j && own(j) && j.valid(), "TASK_NOT_FOUND");
    if (q.op === "cancel") {
      this.cancel(j, "TASK_CANCELLED");
      return summary(j);
    }
    assert(q.op === "status", "BAD_TASK_ACTION");
    return { ...summary(j), result: j.data };
  }
}
