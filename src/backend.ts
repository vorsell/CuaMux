import { createInterface } from "node:readline";
import { createHash, randomBytes } from "node:crypto";
import { spawn, type ChildProcess } from "node:child_process";
import { mkdirSync, readFileSync } from "node:fs";
import { createServer } from "node:net";
import { join } from "node:path";
import { auditRpc } from "./tc/errors.ts";
import { connector } from "./tc/transport.ts";
import { processOptions } from "./tc/process.ts";
import type { Compatibility } from "./tc/compatibility.ts";
import { Startup } from "./startup.ts";
import { setTimeout as delay } from "node:timers/promises";
import { Fault, assert, int } from "./core.ts";
import type { Rpc } from "./tc/types.ts";
import {
  validateAccessibility,
  type AccessibilityConfig,
} from "./accessibility.ts";
import type { ResultConfig } from "./results.ts";
import { validatePolicy, type Policy } from "./manager/control.ts";
import { validateOperations, type OperationConfig } from "./manager/stop.ts";
import { createAudit } from "./audit.ts";

export const root = process.cwd(),
  runtime = join(root, ".runtime"),
  logs = join(root, "logs");
export const cfg = JSON.parse(
  process.env.TCM_LAUNCH_CONFIG ??
    readFileSync(join(root, "config/default.json"), "utf8"),
) as Policy &
  OperationConfig & {
    node: string;
    sdk: string;
    spacesd: string;
    sha256: string;
    cuaLogs: string;
    port: number;
    startupSeconds: number;
    leaseSeconds: number;
    idleSeconds: number;
    idleAction: import("./manager/lifecycle.ts").IdleAction;
    chainSeconds: number;
    requestSeconds: number;
    rpcSeconds: number;
    waitSeconds: number;
    maxWaitSeconds: number;
    waitPollMs: number;
    waitStableMs: number;
    quality: number;
    maxDimension: number;
    accessibility: AccessibilityConfig;
    results: ResultConfig;
    logging: boolean;
    logDays: number;
    logMiB: number;
  };
delete process.env.TCM_LAUNCH_CONFIG;
validatePolicy(cfg);
validateOperations(cfg);
validateAccessibility(cfg.accessibility);
int(cfg.port, 1024, 65535);
int(cfg.startupSeconds, 2, 120);
int(cfg.leaseSeconds, 1, 86400);
int(cfg.idleSeconds, 1, 86400);
int(cfg.chainSeconds, 0, 86400);
assert(
  ["auto", "standby", "exit", "keepAlive"].includes(cfg.idleAction),
  "BAD_IDLE_ACTION",
);
int(cfg.requestSeconds, 1, 300);
int(cfg.rpcSeconds, 1, 60);
int(cfg.waitSeconds, 1, 300);
int(cfg.maxWaitSeconds, 1, 300);
int(cfg.waitPollMs, 100, 5000);
int(cfg.waitStableMs, 0, 5000);
int(cfg.quality, 1, 100);
int(cfg.maxDimension, 0, 16384);
int(cfg.logDays, 1, 365);
int(cfg.logMiB, 1, 1024);
export function readKey(name: string) {
  const key = readFileSync(join(runtime, name), "utf8").trim();
  assert(/^[a-f0-9]{64}$/.test(key), "INVALID_KEY");
  return key;
}

export const { auditFiles, history, audit } = createAudit(cfg, logs);

export type BackendOptions = { port: number; runtime: string; logs: string };
export function verifyBinary() {
  const hash = createHash("sha256")
    .update(readFileSync(cfg.spacesd))
    .digest("hex");
  assert(hash === cfg.sha256, "UNEXPECTED_SPACESD_BINARY");
  return hash;
}

export async function available(port: number) {
  return new Promise<number>((ok, fail) => {
    const server = createServer();
    server.once("error", () => fail(new Fault("PORT_IN_USE")));
    server.listen(port, "127.0.0.1", () => {
      const addr = server.address();
      assert(addr && typeof addr !== "string", "BAD_PORT");
      server.close(() => ok(addr.port));
    });
  });
}
export class Backend {
  child?: ChildProcess;
  window?: import("./wait.ts").NativeSubmit;
  protected client?: Rpc;
  get pid() {
    return this.child?.pid;
  }
  level?: import("./privilege.ts").ProcessLevel;
  closing = false;
  exit: () => void;
  compatibility?: Compatibility;
  get version() {
    return this.compatibility?.spacesdVersion ?? "";
  }
  get a11y() {
    const info = this.compatibility;
    if (!info) return;
    return info.treeAvailable ?? undefined;
  }
  readonly options: BackendOptions;
  protected dispose?: () => void;
  constructor(
    exit: () => void,
    options: BackendOptions = { port: cfg.port, runtime, logs: cfg.cuaLogs },
  ) {
    this.options = options;
    this.exit = exit;
  }
  async start(startup = new Startup(cfg.startupSeconds)) {
    startup.remaining();
    verifyBinary();
    const { port, runtime, logs } = this.options;
    const address = "127.0.0.1:" + port;
    await startup.wait("port", () => available(port));
    startup.stage = "runtime";
    const token = randomBytes(32).toString("hex");
    const { dir, sdkEnv, env, args } = processOptions(
      address,
      logs,
      runtime,
      token,
    );
    mkdirSync(dir, { recursive: true });
    const connect = await startup.wait("sdk", async () => {
      const open = await connector(cfg.sdk, address, token, sdkEnv.CUA_HOME);
      if (this.closing) {
        open.dispose();
        throw new Fault("SPACESD_EXITED");
      }
      this.dispose = open.dispose;
      return open;
    });
    startup.stage = "spawn";
    assert(!this.closing, "SPACESD_EXITED");
    const child = (this.child = spawn(cfg.spacesd, args, {
      env,
      windowsHide: true,
      stdio: ["ignore", "ignore", "pipe"],
    }));
    child.once("exit", () => {
      if (!this.closing && this.client) this.exit();
    });
    let failed = false;
    child.once("error", () => {
      failed = true;
    });
    // Never persist raw service output: it may include file names or input data.
    const errors = createInterface({ input: child.stderr });
    errors.on("line", (line) => {
      // Keep only severity and a fingerprint, never credentials, window names or request bodies.
      const match = /\b(ERROR|WARN|WARNING)\b/i.exec(line);
      if (match)
        audit(
          {
            level: match[1].toUpperCase(),
            fingerprint: createHash("sha256")
              .update(line)
              .digest("hex")
              .slice(0, 16),
          },
          dir,
          "spacesd",
        );
    });
    child.once("spawn", () =>
      audit({ event: "spawn", pid: child.pid }, dir, "spacesd"),
    );
    child.once("exit", (exitCode, signal) =>
      audit({ event: "exit", exitCode, signal }, dir, "spacesd"),
    );

    await this.handshake(startup, connect, child, () => failed);
  }
  protected async handshake(
    startup: Startup,
    connect: Awaited<ReturnType<typeof connector>>,
    child: ChildProcess,
    didFail: () => boolean,
  ) {
    for (;;) {
      const failed = didFail();
      await delay(Math.min(100, startup.remaining()));
      assert(!failed, "SPACESD_SPAWN_FAILED");
      assert(
        child.exitCode === null && child.signalCode === null && !this.closing,
        "SPACESD_EXITED",
      );
      startup.attempts++;
      try {
        const { rpc, info } = await startup.wait("connect", () =>
          connect(startup.remaining, () => {
            startup.stage = "compatibility";
          }),
        );
        assert(
          !failed &&
            child.exitCode === null &&
            child.signalCode === null &&
            !this.closing,
          "SPACESD_EXITED",
        );
        this.compatibility = info;
        this.client = rpc;
        startup.stage = "ready";
        return;
      } catch (e) {
        if (
          !(e instanceof Fault) ||
          !["SPACESD_CONNECT_PENDING", "RPC_TIMEOUT", "RPC_FAILED"].includes(
            e.code,
          )
        )
          throw e;
        const category = auditRpc(e)?.category;
        if (
          category === "InvalidArgument" ||
          category === "InvalidResponse" ||
          category === "PermissionDenied" ||
          category === "Unauthenticated"
        )
          throw e;
        startup.last = e;
      }
    }
  }
  rpc: Rpc = async (method, args, timeout) => {
    const client = this.client;
    if (!client || this.closing || this.child?.exitCode !== null)
      throw new Fault("SERVICE_DOWN", {
        rpcDispatched: false,
        dispatched: false,
      });
    const ms = Math.max(1, Math.min(cfg.rpcSeconds * 1000, timeout));
    return client(method, args, ms);
  };
  close() {
    if (this.closing) return;
    this.closing = true;
    this.client = undefined;
    try {
      this.dispose?.();
    } catch {
      /* A failed SDK cleanup must not strand the child. */
    }
    this.dispose = undefined;
    this.stopChild();
  }
  protected stopChild() {
    if (this.child?.pid && this.child.exitCode === null && !this.child.killed)
      this.child.kill();
  }
}
