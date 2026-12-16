import { probeMode } from "./probe-manager.ts";
import { Startup } from "./startup.ts";
import { auditRpc } from "./tc/errors.ts";
import { createServer, type Socket } from "node:net";
import { createHmac, randomBytes } from "node:crypto";
import { setTimeout as delay } from "node:timers/promises";
import { Backend, readKey, cfg, audit, history } from "./backend.ts";
import {
  Registry,
  assert,
  int,
  obj,
  str,
  matches,
  Fault,
  type Obj,
} from "./core.ts";
import { requestSeconds, validateWait } from "./wait.ts";
import { Desktop } from "./desktop.ts";
import { launchApp } from "./tc/windows.ts";

import { Results } from "./results.ts";
import { validateOutput, present } from "./output.ts";
import { readScope } from "./scope.ts";

const startup = new Startup(
  cfg.startupSeconds,
  process.argv[2] === undefined ? undefined : Number(process.argv[2]),
);
let startupFailure: Obj | undefined;
const key = readKey("ipc.key");
const mac = (v: string) => createHmac("sha256", key).update(v).digest("hex");
const pipe = "\\\\.\\pipe\\tcm-" + mac("pipe").slice(0, 32);
const sessions = new Registry(cfg.leaseSeconds * 1000);
const results = new Results(cfg.results, cfg.accessibility);
let pinned = false,
  active = 0,
  closing = false,
  idleSince = 0,
  ready = false;
const backend = new Backend(() => shutdown("SPACESD_EXITED"));
const native = await import("./win32.ts")
  .then((m) => m.win32)
  .catch(() => undefined);
const desktop = new Desktop(backend.rpc, native, cfg);
if (desktop.ax)
  desktop.ax.onRead = (timing, probe, code) =>
    audit({ action: "getTree", probe, code, ...timing });
function status() {
  return {
    nativeWindows: !!native,
    inputWait: true,
    resultPaging: true,
    accessibility: backend.a11y ?? null,
    maxWaitSeconds: cfg.maxWaitSeconds,
    instance: sessions.instance,
    managerPid: process.pid,
    spacesdPid: backend.child?.pid,
    version: backend.version,
    compatibility: backend.compatibility,
    startupSeconds: cfg.startupSeconds,
    pinned,
    sessions: sessions.items.size,
    leases: [...sessions.items.values()].reduce((n, s) => n + s.leases.size, 0),
    inFlight: Math.max(0, active - 1),
    idleSeconds: cfg.idleSeconds,
    leaseSeconds: cfg.leaseSeconds,
  };
}
function maintain() {
  sessions.sweep();
  desktop.ax?.sweep(sessions.items);
  results.sweep();
  if (!ready || pinned || active || sessions.items.size) {
    idleSince = 0;
    return;
  }
  if (!idleSince) idleSince = Date.now();
  if (Date.now() - idleSince >= cfg.idleSeconds * 1000) shutdown("IDLE_EXIT");
}
async function bind(q: Obj, end: number) {
  for (;;) {
    const ws = await desktop.windows(end);
    try {
      return desktop.bind(ws, q);
    } catch (e) {
      if (!(
        e instanceof Fault &&
        e.code === "WINDOW_NOT_FOUND" &&
        q.wait === true
      ))
        throw e;
    }
    assert(Date.now() + 250 < end, "TIMEOUT");
    await delay(250);
  }
}
async function dispatch(q: Obj, signal: AbortSignal) {
  const action = str(q.action, 32);
  validateOutput(q);
  const mode = probeMode(q);
  const seconds = requestSeconds(q, cfg);
  // Allow setup time for a single fixed sleep exactly at the cap. Its
  // duration is validated separately and it cannot dispatch further steps.
  const end =
    Date.now() +
    seconds * 1000 +
    (action === "wait" && q.ms === seconds * 1000 ? 1000 : 0);
  if (q.diagnostic !== undefined)
    assert(
      action === "info" && typeof q.diagnostic === "boolean",
      "BAD_DIAGNOSTIC_ACTION",
    );
  const scope = readScope(q);
  if (
    [
      "start",
      "status",
      "stop",
      "sessions",
      "result",
      "release-many",
      "history",
      "windows",
      "acquire",
      "release",
      "heartbeat",
      "target",
      "launch",
    ].includes(action)
  )
    validateWait(q, false);
  if (q.all !== undefined)
    assert(
      typeof q.all === "boolean" && ["history", "sessions"].includes(action),
      "BAD_ALL",
    );
  sessions.sweep();
  switch (action) {
    case "start":
      pinned = true;
      return status();
    case "status":
      return status();
    case "stop":
      assert(active === 1 && !sessions.items.size, "SERVICE_BUSY");
      closing = true;
      return { stopping: true };
    case "result":
      return results.request(scope, q, end);
    case "sessions":
      return sessions.list(q.all === true ? undefined : scope.owner);
    case "release-many": {
      assert(
        Array.isArray(q.credentials) && q.credentials.length <= 1000,
        "BAD_CREDENTIALS",
      );
      return {
        released: sessions.releaseMany(scope.owner, q.credentials.map(obj)),
      };
    }
    case "history":
      return history(
        int(q.last ?? 20, 1, 500),
        q.session ? str(q.session) : undefined,
        q.all === true ? undefined : scope.owner.slice(0, 24),
      );
    case "windows":
      return desktop.windows(end, q);
    case "acquire": {
      const target =
        q.pid !== undefined ||
        q.target !== undefined ||
        q.windowId !== undefined ||
        q.title !== undefined
          ? await bind(q, end)
          : undefined;
      const lease = sessions.acquire({
        ...scope,
        target,
        quality: int(q.quality ?? cfg.quality, 1, 100),
        maxDimension: int(q.maxDimension ?? cfg.maxDimension, 0, 16384),
      });
      if (!target) return lease;
      const accessibility = await sessions.use(lease, () =>
        Promise.resolve(desktop.probeBound(target, end, mode, q)),
      );
      return {
        ...lease,
        accessibility,
        expires: sessions.items.get(lease.session)?.leases.get(lease.lease)
          ?.expires,
      };
    }
  }
  return sessions.use(
    q,
    async (s) => {
      switch (action) {
        case "release":
          return { released: s.id };
        case "heartbeat":
          return { session: s.id, leaseSeconds: cfg.leaseSeconds };
        case "target":
          s.target = await bind(q, end);
          s.frame = undefined;
          desktop.ax?.discard(s);
          return {
            ...s.target,
            accessibility: await desktop.probeBound(s.target, end, mode, q),
          };
        case "launch": {
          assert(
            q.confirm === true && q.foreground === true,
            "CONFIRM_REQUIRED",
          );
          const executable = str(q.executable, 1024);
          assert(
            /^[a-z]:[\\/].+\.exe$/i.test(executable),
            "LOCAL_EXE_REQUIRED",
          );
          return desktop.locks.run(
            ["foreground"],
            async () => {
              desktop.ax?.discard(s);
              return launchApp(backend.rpc, executable, end - Date.now());
            },
            s,
          );
        }
        default:
          return desktop.execute(s, q, end, signal);
      }
    },
    action === "release",
  );
}

function shutdown(reason: string) {
  if (backend.closing) return;
  closing = true;
  audit({ action: "shutdown", reason });
  desktop.ax?.close();
  backend.close();
  server.close();
  setTimeout(() => process.exit(0), 350);
}
function accept(socket: Socket) {
  socket.setTimeout(
    (Math.max(cfg.requestSeconds, cfg.maxWaitSeconds) + 20) * 1000,
    () => socket.destroy(),
  );
  socket.on("error", () => socket.destroy());
  socket.setEncoding("utf8");
  let buf = "",
    challenge = "",
    sent = false;
  socket.on("data", (chunk) => {
    if (sent) return;
    buf += chunk;
    if (buf.length > 524288) {
      socket.destroy();
      return;
    }
    if (!buf.endsWith("\n")) return;
    const line = buf.trimEnd();
    buf = "";
    if (!challenge) {
      if (!/^[a-f0-9]{64}$/.test(line)) {
        socket.destroy();
        return;
      }
      challenge = randomBytes(32).toString("hex");
      socket.write(challenge + mac("server:" + line + challenge) + "\n");
      return;
    }
    const raw = line.slice(64);
    if (!matches(mac("request:" + challenge + raw), line.slice(0, 64))) {
      socket.destroy();
      return;
    }
    sent = true;
    void respond(socket, raw);
  });
}
async function respond(socket: Socket, raw: string) {
  const start = Date.now();
  let probeStats: Obj | undefined;
  let rpcDiagnostic: ReturnType<typeof auditRpc>;
  let q: Obj = {},
    code = "OK",
    stop = false;
  if (!ready || closing) {
    socket.end(
      JSON.stringify(
        startupFailure ?? {
          ok: false,
          error: closing ? "STOPPING" : "STARTING",
          details: closing ? undefined : startup.details(),
        },
      ) + "\n",
    );
    return;
  }
  active++;
  try {
    q = obj(JSON.parse(raw));
    const abort = new AbortController();
    socket.once("close", () => abort.abort());
    const data = await dispatch(q, abort.signal);
    if (q.action === "acquire") q.session = obj(data).session;
    if (
      ["acquire", "target", "info"].includes(String(q.action)) &&
      data &&
      typeof data === "object"
    ) {
      const probe = (data as Obj).accessibility as Obj | undefined;
      if (probe)
        probeStats = {
          status: probe.status,
          source: probe.source,
          coverage: probe.coverage,
          waitedMs: probe.waitedMs,
          elapsedMs: probe.elapsedMs,
        };
    }
    stop = q.action === "stop";
    if (q.action === "result") idleSince = 0;
    socket.end(
      JSON.stringify({ ok: true, ...present(results, q, data) }) + "\n",
      () => {
        if (stop) shutdown("MANUAL_STOP");
      },
    );
  } catch (e) {
    code = e instanceof Fault ? e.code : "REQUEST_FAILED";
    rpcDiagnostic = auditRpc(e);
    socket.end(
      JSON.stringify({
        ok: false,
        error: code,
        details: e instanceof Fault ? e.details : undefined,
      }) + "\n",
    );
  } finally {
    active--;
    const action =
      typeof q.action === "string" && /^[a-z-]{1,32}$/.test(q.action)
        ? q.action
        : "invalid";
    if (!["history", "status", "sessions", "result"].includes(action))
      audit({
        action,
        owner:
          typeof q.owner === "string" && /^[a-f0-9]{64}$/.test(q.owner)
            ? q.owner.slice(0, 24)
            : undefined,
        session:
          typeof q.session === "string" && /^[a-f0-9-]{36}$/.test(q.session)
            ? q.session
            : undefined,
        code,
        rpc: rpcDiagnostic,
        probe: probeStats,
        elapsedMs: Date.now() - start,
      });
    if (stop) setTimeout(() => shutdown("MANUAL_STOP"), 500);
    if (sessions.items.size || q.action === "release") idleSince = 0;
    maintain();
  }
}
const server = createServer(accept);
server.on("error", () => {
  backend.close();
  process.exit(2);
});
process.on("exit", () => backend.close());
process.on("SIGINT", () => shutdown("INTERRUPT"));
process.on("SIGTERM", () => shutdown("TERMINATE"));
server.listen(pipe, async () => {
  try {
    await backend.start(startup);
    if (desktop.ax) desktop.ax.backendSupported = backend.a11y;
    ready = true;
    audit({
      action: "startup",
      pid: process.pid,
      version: backend.version,
      compatibility: backend.compatibility?.status,
      attempts: startup.attempts,
      elapsedMs: Date.now() - startup.started,
    });
    setInterval(maintain, 1000);
    maintain();
  } catch (e) {
    const code =
      e instanceof Fault
        ? e.code
        : startup.stage === "sdk"
          ? "SDK_LOAD_FAILED"
          : "START_FAILED";
    const details = startup.details(e);
    startupFailure = { ok: false, error: code, details };
    closing = true;
    backend.close();
    audit({ action: "startup", code, ...details });
    // Keep only the authenticated failure response available for one launcher poll.
    setTimeout(() => {
      server.close();
      process.exit(1);
    }, 600);
  }
});
