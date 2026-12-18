import { randomUUID } from "node:crypto";
import { Backend, cfg, audit } from "../backend.ts";
import { assert, Fault, type Obj, type Session } from "../core.ts";
import { Desktop } from "../desktop.ts";
import { WindowAccess } from "../manager/window-access.ts";
import { SnapshotCache } from "../snapshot-cache.ts";
import { Startup } from "../startup.ts";
import type { NativeWindows } from "../wait.ts";
import { privileges } from "../privilege.ts";

export type Executor = {
  id: string;
  desktop: Desktop;
  backend: Backend;
};

// The two slots share Manager-owned leases,
// inter-window locks and the global snapshot budget, regardless of generation.
export class ExecutionRouter {
  readonly access: WindowAccess;
  readonly snapshots: SnapshotCache;
  private startupSeconds: number;
  get live() {
    return this.current;
  }
  private native?: NativeWindows;
  private sessions: Map<string, Session>;
  private log: typeof audit;
  private create: (exit: () => void) => Backend;
  private starting?: Promise<Executor>;
  private pending?: Backend;
  private stopping?: Promise<void>;
  private current?: Executor;
  private closed = false;
  private failure?: Obj;
  private startup?: Startup;
  constructor(
    sessions: Map<string, Session>,
    native?: NativeWindows,
    create: (exit: () => void) => Backend = (exit) => new Backend(exit),
    log: typeof audit = audit,
    shared?: ExecutionRouter,
  ) {
    this.access = shared?.access ?? new WindowAccess(cfg.chainSeconds);
    this.snapshots = shared?.snapshots ?? new SnapshotCache(cfg.accessibility);
    this.startupSeconds = shared
      ? cfg.requests.timeoutSeconds
      : cfg.startupSeconds;
    this.log = log;
    this.sessions = sessions;
    this.native = native;
    this.create = create;
  }
  get busy() {
    return !!(
      this.starting ||
      this.stopping ||
      this.current?.desktop.releaseUnconfirmed
    );
  }
  status() {
    const backend = this.current?.backend;
    return {
      state: this.current ? "running" : "standby",
      backend: {
        state: this.current
          ? "running"
          : this.starting
            ? "starting"
            : this.stopping
              ? "stopping"
              : "stopped",
        instance: this.current?.id,
        port: backend?.options?.port ?? this.pending?.options?.port ?? cfg.port,
        lastError: this.failure,
        startup: this.startup?.details(),
        releaseUnconfirmed: this.current?.desktop.releaseUnconfirmed ?? false,
      },
      spacesdPid: backend?.pid ?? backend?.child?.pid,
      accessibility: backend?.a11y ?? null,
      compatibility: backend?.compatibility ?? null,
      version: backend?.version ?? "",
      privilege: privileges(
        this.reader(backend),
        backend?.pid ?? backend?.child?.pid,
      ),
    };
  }
  private reader(backend?: Backend) {
    const native = this.native?.processLevel,
      high = backend?.level;
    return high && native
      ? (pid: number) => (pid === high.pid ? high : native(pid))
      : native;
  }
  sweep() {
    this.access.sweep(this.sessions);
    this.current?.desktop.ax?.sweep(this.sessions);
  }
  selected(s: Session) {
    assert(s.target, "NO_TARGET");
    assert(this.current && s.executor === this.current.id, "STALE_EXECUTOR");
    return this.current;
  }
  check(executor: Executor) {
    assert(this.current === executor, "STALE_EXECUTOR");
  }
  wake(end: number) {
    assert(!this.closed, "STOPPING");
    if (this.current) return Promise.resolve(this.current);
    if (!this.starting) {
      this.starting = this.open(new Startup(this.startupSeconds, end)).finally(
        () => {
          this.starting = undefined;
          this.startup = undefined;
          this.pending = undefined;
        },
      );
    }
    return this.starting;
  }
  private async open(startup: Startup): Promise<Executor> {
    this.startup = startup;
    const id = randomUUID();
    const backend = this.create(() => {
      if (this.current?.id !== id) return;
      this.failure = { code: "SPACESD_EXITED" };
      this.retire("SPACESD_EXITED");
    });
    this.pending = backend;
    try {
      if (this.stopping) await startup.wait("release", () => this.stopping!);
      assert(!this.closed, "STOPPING");
      await backend.start(startup);
      assert(!this.closed, "STOPPING");
      const desktop = new Desktop(
        backend.rpc,
        this.native && {
          bind: (w) => this.native!.bind(w, backend.window),
          processLevel: this.reader(backend),
        },
        cfg,
        {
          instance: id,
          pid: backend.pid ?? backend.child?.pid,
          access: this.access,
          snapshots: this.snapshots,
        },
      );
      desktop.inputPairs = backend.compatibility?.inputPairs ?? null;
      if (desktop.ax) {
        desktop.ax.backendSupported = backend.a11y;
        desktop.ax.onRead = (timing, probe, code) =>
          this.log({ action: "getTree", probe, code, ...timing });
      }
      this.failure = undefined;
      this.current = { id, backend, desktop };
      this.log({
        action: "backend-start",
        pid: backend.pid ?? backend.child?.pid,
        version: backend.version,
        compatibility: backend.compatibility?.status,
        attempts: startup.attempts,
        elapsedMs: Date.now() - startup.started,
      });
      return this.current;
    } catch (e) {
      this.closeBackend(backend);
      const code =
        e instanceof Fault
          ? e.code
          : startup.stage === "sdk"
            ? "SDK_LOAD_FAILED"
            : "START_FAILED";
      const details = startup.details(e);
      this.failure = { code, ...details };
      this.log({ action: "backend-start", code, ...details });
      throw new Fault(code, { ...details, dispatched: false });
    }
  }
  private closeBackend(backend: Backend) {
    const child = backend.child;
    if (child?.pid && child.exitCode === null && child.signalCode === null) {
      // Never start a replacement until the old child has actually released its port.
      const waiting = new Promise<void>((resolve) =>
        child.once("exit", () => resolve()),
      );
      this.stopping = waiting;
      void waiting.then(() => {
        if (this.stopping === waiting) this.stopping = undefined;
      });
    }
    backend.close();
  }
  retire(reason: string) {
    const generation = this.current;
    if (!generation) return;
    this.current = undefined;
    generation.desktop.close();
    for (const s of this.sessions.values())
      if (s.executor === generation.id) {
        s.frame = undefined;
        s.target = undefined;
        s.executor = undefined;
      }
    this.closeBackend(generation.backend);
    this.log({ action: "backend-stop", reason });
  }
  close() {
    if (this.closed) return;
    this.closed = true;
    this.pending?.close();
    this.retire("MANAGER_EXIT");
  }
}
