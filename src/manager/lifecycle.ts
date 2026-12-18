export type IdleAction = "auto" | "standby" | "exit" | "keepAlive";
type Activity = {
  pinned: boolean;
  sessions: number;
  bound: boolean;
  pending: boolean;
  gui: boolean;
};

// Polling, status and heartbeat requests must not extend the executor's lifetime.
export class Lifecycle {
  private since: number | undefined;
  private idleMs: number;
  readonly action: IdleAction;
  constructor(seconds: number, action: IdleAction) {
    this.idleMs = seconds * 1000;
    this.action = action;
  }
  activity() {
    this.since = undefined;
  }
  maintain(now: number, activity: Activity) {
    if (activity.bound || activity.pending) {
      this.activity();
      return;
    }
    this.since ??= now;
    if (now - this.since < this.idleMs || this.action === "keepAlive") return;
    if (
      activity.pinned ||
      activity.sessions ||
      this.action === "standby" ||
      (this.action === "auto" && activity.gui)
    )
      return "standby";
    return "exit";
  }
}
