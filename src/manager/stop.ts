import { AsyncLocalStorage } from "node:async_hooks";
import { assert, Fault, int, type Obj } from "../core.ts";

export type PausePolicy = "finish" | "afterStep" | "cancelPending";
export type OperationConfig = {
  pause: { policy: PausePolicy; whilePaused: "queue" | "reject" };
  emergencyStop: {
    enabled: boolean;
    hotkey: string;
    consume: boolean;
    followElevation: boolean;
    requireManualResume: boolean;
  };
  queue: {
    ttlSeconds: number;
    maxTotal: number;
    maxPerSession: number;
    resultSeconds: number;
    resultMiB: number;
  };
  gui: {
    enabled: boolean;
    startWithManager: boolean;
    startupMode: "window" | "tray";
    closeToTray: boolean;
    minimizeToTray: boolean;
    language: "system" | "zh" | "en";
    theme: "system" | "light" | "dark";
    selfPolicy: "deny" | "readOnly" | "allow";
    restartOnCrash: boolean;
    restartLimit: number;
    restartWindowSeconds: number;
  };
};
export function validateOperations(c: OperationConfig) {
  const { pause: p, emergencyStop: h, queue: q, gui: g } = c;
  assert(
    p &&
      h &&
      g &&
      q &&
      ["finish", "afterStep", "cancelPending"].includes(p.policy) &&
      ["queue", "reject"].includes(p.whilePaused),
    "BAD_PAUSE_POLICY",
  );
  assert(
    ["system", "zh", "en"].includes(g.language) &&
      ["window", "tray"].includes(g.startupMode) &&
      ["system", "light", "dark"].includes(g.theme) &&
      ["deny", "readOnly", "allow"].includes(g.selfPolicy),
    "BAD_GUI_CONFIG",
  );
  assert(
    [
      h.enabled,
      h.consume,
      h.followElevation,
      h.requireManualResume,
      g.enabled,
      g.startWithManager,
      g.closeToTray,
      g.minimizeToTray,
      g.restartOnCrash,
    ].every((v) => typeof v === "boolean"),
    "BAD_OPERATION_FLAGS",
  );
  assert(typeof h.hotkey === "string" && h.hotkey.length <= 64, "BAD_HOTKEY");
  int(q.ttlSeconds, 1, 3600);
  int(q.maxTotal, 1, 1024);
  int(q.maxPerSession, 1, 1024);
  int(q.resultSeconds, 1, 3600);
  int(q.resultMiB, 1, 64);
  int(g.restartLimit, 0, 10);
  int(g.restartWindowSeconds, 1, 3600);
}
type Work = {
  session?: string;
  action: string;
  cancel: AbortController;
  afterStep: boolean;
  completed: number;
  total: number;
  sent: boolean;
  waiting: boolean;
  protect?: (pid: number, input: boolean, foreground: boolean) => void;
};
const activeStep = new AsyncLocalStorage<Work>();
export function stepStart() {
  const w = activeStep.getStore();
  if (!w) return;
  assert(!w.afterStep, "PAUSED_AFTER_STEP");
  assert(!w.cancel.signal.aborted, "OPERATION_CANCELLED");
  w.sent = false;
  w.waiting = true;
}
export function markSent() {
  const w = activeStep.getStore();
  if (w) {
    assert(!w.cancel.signal.aborted, "OPERATION_CANCELLED");
    w.sent = true;
    w.waiting = false;
  }
}
export function stepFinished() {
  const w = activeStep.getStore();
  if (w) {
    w.completed++;
    w.waiting = false;
    w.sent = false;
  }
}
export function protectTarget(pid: number, input: boolean, foreground = false) {
  const w = activeStep.getStore();
  if (!w) return;
  assert(!w.cancel.signal.aborted, "OPERATION_CANCELLED");
  w.protect?.(pid, input, foreground);
}

export class RunGate {
  private config: OperationConfig;
  private jobs = new Set<Work>();
  private pausedSessions = new Set<string>();
  private mode: "running" | "paused" | "draining" | "emergency" = "running";
  private since = 0;
  private stats = {
    completed: 0,
    cancelled: 0,
    unknown: 0,
    releaseUnconfirmed: 0,
  };
  private policy: PausePolicy;
  private clock: () => number;
  constructor(config: OperationConfig, clock = Date.now) {
    this.config = config;
    this.policy = config.pause.policy;
    this.clock = clock;
  }
  get active() {
    return this.jobs.size;
  }
  get stopped() {
    return this.mode !== "running";
  }
  get emergency() {
    return this.mode === "emergency";
  }
  get draining() {
    return this.mode === "draining";
  }
  blocked(session?: string) {
    return this.stopped || !!(session && this.pausedSessions.has(session));
  }
  summary(session: string) {
    const job = [...this.jobs].find((j) => j.session === session);
    return {
      paused: this.pausedSessions.has(session),
      action: job?.action,
      completed: job?.completed,
      total: job?.total,
    };
  }
  status() {
    return {
      mode: this.mode,
      policy: this.policy,
      since: this.since || undefined,
      active: this.active,
      waiting: [...this.jobs].filter((j) => j.waiting).length,
      pausedSessions: this.pausedSessions.size,
      ...this.stats,
    };
  }
  ensure(session?: string, queue = false, accepted = false) {
    if (this.emergency)
      throw new Fault("EMERGENCY_STOPPED", { dispatched: false });
    if (this.draining && !accepted)
      throw new Fault("NOT_ACCEPTING", { dispatched: false });
    if (this.mode === "paused" || (session && this.pausedSessions.has(session)))
      assert(
        queue && this.config.pause.whilePaused === "queue",
        "EXECUTION_PAUSED",
      );
  }
  private interrupt(w: Work, policy: PausePolicy) {
    if (policy === "cancelPending") w.cancel.abort();
    else if (policy === "afterStep") w.afterStep = true;
  }
  session(id: string, pause: boolean) {
    if (!pause) this.pausedSessions.delete(id);
    else {
      this.pausedSessions.add(id);
      for (const w of this.jobs)
        if (w.session === id) this.interrupt(w, this.config.pause.policy);
    }
  }
  sweep(live: ReadonlyMap<string, unknown>) {
    for (const id of this.pausedSessions)
      if (!live.has(id)) this.pausedSessions.delete(id);
    if (
      this.emergency &&
      !this.config.emergencyStop.requireManualResume &&
      !this.active &&
      this.clock() - this.since >= 1000
    )
      this.resume();
  }
  pause(policy: unknown = this.config.pause.policy, drain = false) {
    assert(!this.emergency, "EMERGENCY_STOPPED");
    assert(
      policy === "finish" ||
        policy === "afterStep" ||
        policy === "cancelPending",
      "BAD_PAUSE_POLICY",
    );
    this.mode = drain ? "draining" : "paused";
    this.since = this.clock();
    this.policy = drain ? "finish" : policy;
    for (const w of this.jobs) this.interrupt(w, this.policy);
    return this.status();
  }
  halt() {
    this.mode = "emergency";
    this.since = this.clock();
    this.policy = "cancelPending";
    for (const w of this.jobs) this.interrupt(w, "cancelPending");
    return this.status();
  }
  resume() {
    assert(!this.emergency || !this.active, "INPUT_RELEASE_PENDING");
    this.mode = "running";
    this.policy = this.config.pause.policy;
    this.since = 0;
    return this.status();
  }
  async run<T>(
    q: Obj,
    outer: AbortSignal,
    fn: (signal: AbortSignal) => Promise<T>,
    protect?: Work["protect"],
    accepted = false,
  ) {
    const session = typeof q.session === "string" ? q.session : undefined;
    this.ensure(session, false, accepted);
    const w: Work = {
      session,
      action: String(q.action),
      cancel: new AbortController(),
      afterStep: false,
      completed: 0,
      total: Array.isArray(q.steps) ? q.steps.length : 1,
      waiting: true,
      sent: false,
      protect,
    };
    this.jobs.add(w);
    const signal = AbortSignal.any([outer, w.cancel.signal]);
    try {
      const result = await activeStep.run(w, () => fn(signal));
      this.stats.completed += Math.max(1, w.completed);
      return result;
    } catch (e) {
      const fault = e instanceof Fault ? e : undefined;
      const detail = fault?.details as Obj | undefined;
      const unknown =
        detail?.dispatched === null || (w.sent && detail?.dispatched !== false);
      const cancelled =
        signal.aborted ||
        fault?.code === "PAUSED_AFTER_STEP" ||
        fault?.code === "ELEVATION_REVOKED";
      const unconfirmed = fault?.code === "RELEASE_UNCONFIRMED";
      this.stats.completed += w.completed;
      if (unknown) this.stats.unknown++;
      if (unconfirmed) this.stats.releaseUnconfirmed++;
      if (cancelled) {
        const count = Math.max(0, w.total - w.completed - Number(unknown));
        this.stats.cancelled += count;
        throw new Fault(
          unconfirmed
            ? "RELEASE_UNCONFIRMED"
            : unknown
              ? "OUTCOME_UNKNOWN"
              : w.cancel.signal.aborted
                ? "OPERATION_CANCELLED"
                : (fault?.code ?? "OPERATION_CANCELLED"),
          {
            ...detail,
            completed: w.completed,
            cancelled: count,
            unknown,
            releaseUnconfirmed: unconfirmed,
            dispatched: unknown ? null : w.completed > 0,
          },
        );
      }
      throw e;
    } finally {
      this.jobs.delete(w);
    }
  }
}
