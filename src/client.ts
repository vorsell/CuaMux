import { connect, createServer } from "node:net";
import { createHmac, randomBytes } from "node:crypto";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { Fault, assert, obj, matches, str, type Obj } from "./core.ts";

import { ownerDigest, resolveOwner } from "./scope.ts";
type CallerOptions = { owner?: string; context?: string };

// The PowerShell launcher provisions per-user keys and starts the broker.
// No spacesd token is passed to an SDK caller.
export class ManagerClient {
  #actor = randomBytes(32).toString("hex");
  #control?: string;
  #key: string;
  #owner: string;
  #context: string;
  #leases = new Map<string, Obj>();
  constructor(
    projectRoot: string = process.cwd(),
    options: CallerOptions = {},
  ) {
    this.#owner = resolveOwner(options.owner);
    this.#context = options.context ?? process.env.TCM_CONTEXT ?? "default";
    this.#key = readFileSync(
      join(projectRoot, ".runtime", "ipc.key"),
      "utf8",
    ).trim();
    assert(/^[a-f0-9]{64}$/.test(this.#key), "INVALID_KEY");
  }
  async request(q: Obj) {
    const guarded = (step: unknown) =>
      step &&
      typeof step === "object" &&
      ("waitForFocus" in step ||
        "waitForPointerInside" in step ||
        "waitTimeout" in step);
    if (guarded(q) || (Array.isArray(q.steps) && q.steps.some(guarded))) {
      const status = obj(await this.request({ action: "status" }));
      assert(status.inputWait === true, "MANAGER_UPDATE_REQUIRED");
    }
    const mac = (v: string) =>
      createHmac("sha256", this.#key).update(v).digest("hex");
    const owner = ownerDigest(this.#key, this.#owner);
    const peerPipe = [
      "control",
      "request",
      "elevate",
      "acquire",
      "start",
    ].includes(String(q.action))
      ? randomBytes(32).toString("hex")
      : undefined;
    const raw = JSON.stringify({
      ...q,
      peerPipe,
      actor: this.#actor,
      controlProof: this.#control,
      owner,
      context: q.context ?? this.#context,
    });
    assert(raw.length < 524000, "REQUEST_TOO_LARGE");
    const nonce = randomBytes(32).toString("hex");
    const proof = peerPipe ? createServer((socket) => socket.end()) : undefined;
    if (proof)
      await new Promise<void>((ok, fail) => {
        proof.once("error", fail);
        proof.listen("\\\\.\\pipe\\tcm-proof-" + peerPipe, ok);
      });
    const socket = connect("\\\\.\\pipe\\tcm-" + mac("pipe").slice(0, 32));
    socket.setEncoding("utf8");
    socket.setTimeout(320000, () => socket.destroy(new Fault("IPC_TIMEOUT")));
    try {
      socket.write(nonce + "\n");
      let auth = false,
        buf = "";
      for await (const chunk of socket) {
        buf += chunk;
        assert(buf.length < 33554432, "RESPONSE_TOO_LARGE");
        if (!buf.endsWith("\n")) continue;
        if (!auth) {
          const c = buf.slice(0, 64);
          assert(
            matches(mac("server:" + nonce + c), buf.slice(64).trim()),
            "UNTRUSTED_SERVER",
          );
          socket.write(mac("request:" + c + raw) + raw + "\n");
          buf = "";
          auth = true;
          continue;
        }
        const reply = obj(JSON.parse(buf));
        if (!reply.ok) throw new Fault(String(reply.error), reply.details);
        if (reply.capability) this.#control = str(reply.capability, 64);
        return reply.data;
      }
      throw new Fault("CONNECTION_LOST_OUTCOME_UNKNOWN");
    } catch (error) {
      const cause = error as NodeJS.ErrnoException;
      if (
        cause?.syscall === "connect" &&
        (cause.code === "EACCES" || cause.code === "EPERM")
      ) {
        throw new Fault("IPC_ACCESS_DENIED", {
          stage: "connect",
          dispatched: false,
          action: q.action,
          hint: "Check caller sandbox restrictions and named pipe permissions. Verify access with cu status.",
        });
      }
      throw error;
    } finally {
      socket.destroy();
      proof?.close();
    }
  }
  pause(options: Obj = {}) {
    return this.request({ ...options, action: "pause" });
  }
  resume(includeInput = false) {
    return this.request({ action: "resume", includeInput });
  }
  emergency() {
    return this.request({ action: "emergency" });
  }
  schedule(options: Obj) {
    return this.request({ ...options, action: "schedule" });
  }
  gui(op: "show" | "hide" | "restart" | "exit" = "show", options: Obj = {}) {
    return this.request({ ...options, action: "gui", op });
  }
  task(taskId?: string, cancel = false) {
    return this.request({
      action: "task",
      taskId,
      op: !taskId ? "list" : cancel ? "cancel" : "status",
    });
  }
  manage(session: string, op: "pause" | "resume" | "renew" | "release") {
    return this.request({ action: "manage", session, op });
  }
  control(
    op: "status" | "renew" | "release" | "acquire" = "status",
    options: Obj = {},
  ) {
    return this.request({ ...options, action: "control", op });
  }
  authorization(
    op: "create" | "list" | "confirm" | "status" | "deny" | "cancel",
    options: Obj = {},
  ) {
    return this.request({ ...options, action: "request", op });
  }
  async releaseAll() {
    const current = new Map(this.#leases);
    const active = await this.request({ action: "sessions" });
    assert(Array.isArray(active), "BAD_SESSIONS");
    const live = new Set(active.map((item) => obj(item).session));
    const credentials = [];
    for (const [id, proof] of current)
      if (live.has(id)) credentials.push(proof);
    const result = await this.request({ action: "release-many", credentials });
    for (const id of current.keys()) this.#leases.delete(id);
    return result;
  }
  async acquire(options: Obj = {}) {
    assert(options.owner === undefined, "SET_OWNER_ON_CLIENT");
    const context = options.context ?? this.#context;
    const {
      session,
      lease,
      instance,
      token,
      accessibility,
      privilege,
      leaseSeconds,
      expires,
    } = obj(await this.request({ ...options, action: "acquire" }));
    const credentials = { session, lease, instance, token, context };
    const id = str(session);
    this.#leases.set(id, credentials);
    const run = async (action: string, params: Obj = {}) => {
      if (action === "release" && !this.#leases.has(id)) return;
      const result = await this.request({ ...params, action, ...credentials });
      if (action === "release") this.#leases.delete(id);
      return result;
    };
    return {
      session,
      context,
      accessibility,
      privilege,
      leaseSeconds,
      expires,
      heartbeat: () => run("heartbeat"),
      elevate: (args: Obj = {}) => run("elevate", args),
      releaseElevation: () => run("elevate", { op: "release" }),
      run,
      tree: (args: Obj = {}) => run("tree", args),
      find: (args: Obj = {}) => run("find", args),
      snapshot: (args: Obj = {}) => run("snapshot", args),
      diff: (args: Obj = {}) => run("diff", args),
      element: (id: string | number, args: Obj = {}) =>
        run("element", { ...args, id }),
      release: () => run("release"),
      scrollIntoView: (snapshotId: string, id: string | number) =>
        run("scroll-into-view", { snapshotId, id }),
      clickElement: (snapshotId: string, id: string | number) =>
        run("click", { snapshotId, id }),
      setValue: (snapshotId: string, id: string | number, value: string) =>
        run("set", { snapshotId, id, value }),
      click: (x: number, y: number) => run("click", { x, y }),
      key: (key: string) => run("key", { key }),
      shot: (args: Obj = {}) => run("shot", args),
      async [Symbol.asyncDispose]() {
        await run("release");
      },
    };
  }
}
