import { assert, int, type Obj } from "../core.ts";

type Target = "manager" | "elevated";
type Plan = {
  target: Target;
  kind: "after" | "at" | "idle" | "empty";
  deadline?: number;
  delay: number;
  created: number;
};
export class Schedules {
  private plans = new Map<Target, Plan>();
  private now: () => number;
  constructor(now = Date.now) {
    this.now = now;
  }
  get any() {
    return !!this.plans.size;
  }
  status() {
    return [...this.plans.values()].map((p) => ({
      ...p,
      remainingSeconds:
        p.deadline === undefined
          ? null
          : Math.max(0, Math.ceil((p.deadline - this.now()) / 1000)),
    }));
  }
  set(q: Obj, sessionCount: number) {
    const now = this.now(),
      target = q.elevated === true ? "elevated" : "manager";
    const choices = ["afterSeconds", "idleSeconds", "at", "cancel"].filter(
      (k) => q[k] !== undefined,
    );
    assert(
      choices.length === 1 &&
        (!q.whenNoSessions || choices[0] === "idleSeconds"),
      "BAD_STOP_SCHEDULE",
    );
    if (q.cancel === true)
      return {
        target,
        cancelled: this.plans.delete(target),
        plans: this.status(),
      };
    let deadline: number | undefined,
      kind: Plan["kind"],
      delay = 0;
    if (q.at !== undefined) {
      assert(
        typeof q.at === "string" && /^([01]\d|2[0-3]):[0-5]\d$/.test(q.at),
        "BAD_STOP_TIME",
      );
      const [h, m] = q.at.split(":").map(Number),
        d = new Date(now);
      d.setHours(h, m, 0, 0);
      if (d.getTime() <= now) d.setDate(d.getDate() + 1);
      deadline = d.getTime();
      kind = "at";
    } else {
      delay = int(q.afterSeconds ?? q.idleSeconds, 1, 2592000) * 1000;
      kind =
        q.afterSeconds !== undefined
          ? "after"
          : q.whenNoSessions
            ? "empty"
            : "idle";
      if (kind !== "empty" || sessionCount === 0) deadline = now + delay;
    }
    this.plans.set(target, { target, kind, deadline, created: now, delay });
    return { target, scheduled: true, plans: this.status() };
  }
  activity(elevated: boolean) {
    for (const p of this.plans.values())
      if (p.kind === "idle" && (p.target === "manager" || elevated))
        p.deadline = this.now() + p.delay;
  }
  due(
    sessions: number,
    elevatedSessions: number,
    busy: boolean,
    highBusy: boolean,
  ) {
    const expired: Target[] = [];
    for (const p of this.plans.values()) {
      const now = this.now();
      if (p.kind === "empty") {
        if (p.target === "manager" ? sessions : elevatedSessions) {
          p.deadline = undefined;
          continue;
        }
        p.deadline ??= now + p.delay;
      }
      if (p.kind === "idle" && (p.target === "manager" ? busy : highBusy)) {
        p.deadline = now + p.delay;
        continue;
      }
      if (p.deadline !== undefined && now >= p.deadline) {
        this.plans.delete(p.target);
        expired.push(p.target);
      }
    }
    return expired;
  }
}
