import { drainHelpers } from "./helper-files.ts";
import { Gui } from "./manager/gui.ts";
import { panelActions } from "./manager/panel-actions.ts";
import { Operations } from "./manager/operations.ts";
import { markSent, protectTarget } from "./manager/stop.ts";
import { Permissions, type Access } from "./manager/permissions.ts";
import { caller } from "./manager/peer.ts";
import { probeMode } from "./probe-manager.ts";
import { Lifecycle } from "./manager/lifecycle.ts";
import { ExecutionRouter } from "./execution/router.ts";
import { auditRpc } from "./tc/errors.ts";
import { createServer, type Socket } from "node:net";
import { createHmac, randomBytes } from "node:crypto";
import { setTimeout as delay } from "node:timers/promises";
import { readKey, cfg, audit, history } from "./backend.ts";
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
import type { Desktop } from "./desktop.ts";
import { launchApp } from "./tc/windows.ts";

import { Results } from "./results.ts";
import { validateOutput, present } from "./output.ts";

const key = readKey("ipc.key");
const mac = (v: string) => createHmac("sha256", key).update(v).digest("hex");
const pipe = "\\\\.\\pipe\\tcm-" + mac("pipe").slice(0, 32);
const sessions = new Registry(cfg.leaseSeconds * 1000);
const results = new Results(cfg.results, cfg.accessibility);
let pinned = false,
  active = 0,
  closing = false,
  closingStarted = false;
const native = await import("./win32.ts")
  .then((m) => m.win32)
  .catch(() => undefined);
// A launcher deadline applies only to the first cold start. A later wake
// from standby owns a fresh budget and cannot inherit an expired deadline.
let bootDeadline = Number(process.argv[2]) || undefined;
const lifecycle = new Lifecycle(cfg.idleSeconds, cfg.idleAction);
const normal = new ExecutionRouter(sessions.items, native);
const permissions = new Permissions(sessions, normal, results, native);
const elevation = permissions.elevation;
const operations = new Operations(sessions, permissions, shutdown, native);
if (!permissions.managerHigh)
  elevation.onHotkeyHost = (host) => operations.key.follow(host);
const gui = new Gui(
  panelActions(sessions, normal, permissions, operations, {
    pinned: () => pinned,
    pin: (v) => {
      pinned = v;
    },
    foreground: () => native?.foregroundPid?.(),
    activity: () => lifecycle.activity(),
  }),
);
operations.protect = (pid, input, foreground) =>
  gui.guard(pid, input, foreground);
async function status() {
  return {
    ...operations.status(await operations.key.snapshot()),
    gui: gui.status(),
    nativeWindows: !!native,
    inputWait: true,
    resultPaging: true,
    running: true,
    idleAction: cfg.idleAction,
    chainSeconds: cfg.chainSeconds,
    ...elevation.primary.status(),
    elevation: elevation.status(),
    managerElevated: permissions.managerHigh,
    maxWaitSeconds: cfg.maxWaitSeconds,
    instance: sessions.instance,
    managerPid: process.pid,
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
  if (closing) return;
  sessions.sweep();
  normal.sweep();
  permissions.sweep();
  results.sweep();
  operations.maintain();
  gui.refresh();
  if (active || closing) return;
  const next = lifecycle.maintain(Date.now(), {
    pinned: pinned || operations.retain,
    sessions: sessions.items.size,
    bound: [...sessions.items.values()].some((s) => !!s.target),
    pending:
      normal.busy ||
      elevation.busy ||
      operations.gate.active > 0 ||
      operations.queue.pending,
    gui: gui.running,
  });
  if (next === "exit" && !operations.retain) shutdown("IDLE_EXIT");
  if (next === "standby") normal.retire("IDLE_STANDBY");
}
async function bind(
  desktop: Desktop,
  q: Obj,
  end: number,
  signal: AbortSignal,
) {
  for (;;) {
    assert(!signal.aborted, "CLIENT_DISCONNECTED");
    const ws = await desktop.windows(end);
    try {
      const target = desktop.bind(ws, q);
      protectTarget(target.pid, false);
      return target;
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
async function dispatch(q: Obj, signal: AbortSignal, access: Access) {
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
  const scope = access.caller;
  const router = elevation.primary;
  if (
    [
      "wake",
      "control",
      "request",
      "elevate",
      "hello",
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
      typeof q.all === "boolean" &&
        ["history", "sessions", "request", "elevate"].includes(action),
      "BAD_ALL",
    );
  assert(
    q.leaseSeconds === undefined || action === "acquire",
    "BAD_LEASE_ACTION",
  );
  assert(
    q.privilege === undefined ||
      (action === "windows" && typeof q.privilege === "boolean"),
    "BAD_PRIVILEGE_ACTION",
  );
  sessions.sweep();
  normal.sweep();
  permissions.sweep();
  if (action === "hello") {
    const verified = permissions.hello(q, access);
    await gui.boot(q.gui);
    return verified;
  }
  if (action === "gui") return gui.command(q);

  if (["control", "request", "elevate"].includes(action)) {
    if (!["status", "list"].includes(String(q.op))) lifecycle.activity();
    return permissions.handle(q, access, signal);
  }
  if (
    !["status", "sessions", "history", "result", "heartbeat"].includes(action)
  )
    lifecycle.activity();
  const deadline = bootDeadline;
  if (["start", "acquire", "windows", "wake"].includes(action))
    bootDeadline = undefined;
  const wake = async () => {
    if (elevation.single) {
      assert(router.live, "RESTART_REQUIRED");
      elevation.touch();
    }
    const execution = await router.wake(Math.min(deadline ?? end, end));
    router.check(execution);
    assert(!signal.aborted, "CLIENT_DISCONNECTED");
    assert(Date.now() < end, "TIMEOUT");
    return execution;
  };
  switch (action) {
    case "wake":
    case "start":
      if (action !== "start" || !(await permissions.start(scope, q, signal)))
        await wake();
      if (action === "start") pinned = true;
      return status();
    case "status":
      return status();
    case "stop":
      assert(active === 1 && !sessions.items.size, "SERVICE_BUSY");
      closing = true;
      return { stopping: true };
    case "result":
      return results.request(
        {
          ...elevation.resultScope(scope),
          delegation: permissions.control.generation(scope),
        },
        q,
        end,
      );
    case "sessions":
      return sessions
        .list(q.all === true ? undefined : scope.owner)
        .filter((s) => !q.all || !q.session || q.session === s.session);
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
      return (await wake()).desktop.windows(end, q);
    case "acquire": {
      const leaseSeconds =
        q.leaseSeconds === undefined
          ? cfg.leaseSeconds
          : int(q.leaseSeconds, 1, 86400);
      const defaults = {
        owner: scope.owner,
        context: scope.context,
        leaseSeconds,
        quality: int(q.quality ?? cfg.quality, 1, 100),
        maxDimension: int(q.maxDimension ?? cfg.maxDimension, 0, 16384),
      };
      if (
        q.pid === undefined &&
        q.target === undefined &&
        q.windowId === undefined &&
        q.title === undefined
      )
        return {
          ...sessions.acquire(defaults),
          privilege: router.status().privilege,
        };
      const execution = await wake(),
        { desktop } = execution;
      const target = await bind(desktop, q, end, signal);
      router.check(execution);
      const lease = sessions.acquire({ ...defaults, target });
      try {
        const accessibility = await sessions.use(lease, async (s) => {
          s.executor = execution.id;
          return desktop.probeBound(target, end, mode, q, s.owner);
        });
        router.check(execution);
        assert(!signal.aborted, "CLIENT_DISCONNECTED");
        return {
          ...lease,
          accessibility,
          privilege: desktop.privilege(target),
          expires: sessions.items.get(lease.session)?.leases.get(lease.lease)
            ?.expires,
        };
      } catch (e) {
        sessions.items.delete(lease.session);
        throw e;
      }
    }
  }
  if (action === "heartbeat") {
    const l = await sessions.use(q, async (_s, lease) => lease);
    return {
      session: q.session,
      leaseSeconds: l.ttlMs / 1000,
      expires: l.expires,
    };
  }
  return sessions.use(
    q,
    async (s) => {
      const grant = elevation.get(s, scope);
      if (grant)
        assert(
          !["launch", "target"].includes(action),
          "RELEASE_ELEVATION_FIRST",
        );
      switch (action) {
        case "release":
          elevation.revoke(s);
          permissions.requests.cancelElevations(s);
          return { released: s.id };
        case "target": {
          const execution = await wake(),
            { desktop } = execution;
          const target = await bind(desktop, q, end, signal);
          router.check(execution);
          // Reject a forced probe before replacing a working binding. Once
          // bound, an asynchronous probe must see its target during sweeps.
          if (mode === "manual") desktop.checkAccess(target, s.owner);
          assert(!signal.aborted, "CLIENT_DISCONNECTED");
          desktop.ax?.discard(s);
          s.target = target;
          s.executor = execution.id;
          s.frame = undefined;
          const accessibility = await desktop.probeBound(
            target,
            end,
            mode,
            q,
            s.owner,
          );
          router.check(execution);
          return {
            ...target,
            accessibility,
            privilege: desktop.privilege(target),
          };
        }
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
          const { desktop, backend } = await wake();
          return desktop.locks.run(
            ["foreground"],
            async () => {
              desktop.ax?.discard(s);
              protectTarget(0, true, true);
              markSent();
              return launchApp(backend.rpc, executable, end - Date.now());
            },
            s,
          );
        }
        default:
          return elevation.execute(s, scope, q, end, signal);
      }
    },
    action === "release",
  );
}

function shutdown(reason: string) {
  if (closingStarted) return;
  closingStarted = true;
  closing = true;
  audit({ action: "shutdown", reason });
  gui.close();
  operations.close();
  elevation.close();
  normal.close();
  server.close();
  // Keep the usual socket grace period, then allow outstanding helper exits
  // and transient Windows file locks a bounded time to settle.
  void delay(350).then(async () => {
    if (!(await drainHelpers()))
      audit({ action: "helper_cleanup", code: "CLEANUP_TIMEOUT" });
    process.exit(0);
  });
}
function accept(socket: Socket) {
  socket.setTimeout(
    (Math.max(
      cfg.requests.timeoutSeconds,
      cfg.requestSeconds,
      cfg.maxWaitSeconds,
    ) +
      20) *
      1000,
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
  if (closing) {
    socket.end(JSON.stringify({ ok: false, error: "STOPPING" }) + "\n");
    return;
  }
  active++;
  let finish: ((ok: boolean) => void) | undefined;
  try {
    q = obj(JSON.parse(raw));
    const abort = new AbortController();
    socket.once("close", () => abort.abort());
    const access: Access = { caller: caller(q) };
    finish = permissions.control.track(access.caller, q);
    const before = {
      ...elevation.resultScope(access.caller),
      delegation:
        q.action === "result" ||
        (q.all && ["sessions", "history"].includes(String(q.action)))
          ? permissions.control.generation(access.caller)
          : undefined,
    };
    sessions.sweep();
    permissions.sweep();
    const data = await operations.dispatch(q, access, abort.signal, dispatch);
    if (q.action === "acquire") {
      q.session = obj(data).session;
      permissions.onAcquired(access, str(q.session));
    }
    if (q.output !== undefined || q.action === "result")
      assert(
        before.context === elevation.resultScope(access.caller).context,
        "ELEVATION_CHANGED",
      );
    if (before.delegation)
      assert(
        permissions.control.generation(access.caller) === before.delegation,
        "CONTROL_CHANGED",
      );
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
    socket.end(
      JSON.stringify({
        ok: true,
        capability: access.capability,
        ...present(results, q, data, before),
      }) + "\n",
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
    finish?.(code === "OK");
    active--;
    const action =
      typeof q.action === "string" && /^[a-z-]{1,32}$/.test(q.action)
        ? q.action
        : "invalid";
    if (!["history", "status", "sessions", "result", "task"].includes(action))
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
    maintain();
  }
}
const server = createServer(accept);
server.on("error", () => {
  elevation.close();
  normal.close();
  process.exit(2);
});
process.on("exit", () => {
  gui.close();
  operations.close();
  elevation.close();
  normal.close();
});
process.on("SIGINT", () => shutdown("INTERRUPT"));
process.on("SIGTERM", () => shutdown("TERMINATE"));
server.listen(pipe, () => {
  audit({ action: "startup", pid: process.pid });
  operations.start();
  setInterval(maintain, 250);
  maintain();
});
