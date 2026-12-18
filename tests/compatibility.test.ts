import { test } from "node:test";
import a from "node:assert/strict";
import { Fault, obj } from "../src/core.ts";
import {
  inventory,
  methods,
  parseCapabilities,
  inspectMethods,
} from "../src/tc/compatibility.ts";
import { inspectClient, transport } from "../src/tc/transport.ts";
import { auditRpc, rpcFault } from "../src/tc/errors.ts";
import { setup } from "./fixture.ts";
const caps = {
  version: "0.19.1",
  protocolVersion: 1,
  protocolRevision: 13,
  features: ["windows", "a11y", "launch_app", "background_input"].map(
    (name) => ({ name, supported: true }),
  ),
};
const remaining = () => 2000;
test("SDK inventory recognizes qualified names and refuses missing core methods or incompatible servers", async () => {
  a.equal(
    inspectMethods(inventory.map((m) => "/cua.env.v1." + m)).available,
    inventory.length,
  );
  a.throws(
    () => inspectMethods(inventory.filter((m) => m !== methods.list)),
    /SDK_INCOMPATIBLE/,
  );
  a.throws(
    () => parseCapabilities({ ...caps, protocolVersion: 2 }),
    /PROTOCOL_INCOMPATIBLE/,
  );
  a.throws(
    () => parseCapabilities({ ...caps, protocolVersion: "1" }),
    /INVALID_CAPABILITIES/,
  );
  a.throws(
    () =>
      parseCapabilities({
        ...caps,
        features: [{ name: "windows", supported: false }],
      }),
    /BACKEND_INCOMPATIBLE/,
  );
  const { info } = await inspectClient(
    {
      callJson: async () => JSON.stringify(caps),
      jsonMethods: () => [...inventory],
      hasFeature: async () => {
        throw Error("unexpected");
      },
    },
    "0.31.22",
    remaining,
  );
  a.equal(info.status, "ok");
  a.equal(info.treeAvailable, true);
});
test("optional RPC absence blocks only the affected calls, without a live input probe", async () => {
  const calls: string[] = [];
  const { rpc, info } = await inspectClient(
    {
      jsonMethods: () => inventory.filter((m) => m !== methods.act),
      callJson: async (m) => {
        calls.push(m);
        return JSON.stringify(caps);
      },
    },
    "0.31.22",
    remaining,
  );
  a.deepEqual(calls, [methods.capabilities]);
  a.equal(info.status, "degraded");
  a.equal(info.treeAvailable, true);
  a.deepEqual(info.rpc.missing, [methods.act]);
  await a.rejects(
    rpc(methods.act, {}, 100),
    (e) =>
      e instanceof Fault &&
      e.code === "UNSUPPORTED" &&
      obj(e.details).rpcDispatched === false,
  );
  await rpc(methods.tree, {}, 100);
  await rpc(methods.screenshot, {}, 100);
  a.deepEqual(calls, [methods.capabilities, methods.tree, methods.screenshot]);
});
test("unknown inventory remains partial, missing a11y declaration falls back safely", async () => {
  const { info } = await inspectClient(
    {
      callJson: async () => JSON.stringify({ version: caps.version }),
      hasFeature: async (name) => name === "a11y",
    },
    null,
    remaining,
  );
  a.equal(info.status, "partial");
  a.equal(info.rpc.available, null);
  a.equal(info.treeAvailable, true);
  const { info: other } = await inspectClient(
    {
      callJson: async () => JSON.stringify({ version: caps.version }),
      hasFeature: async () => {
        throw Error("private");
      },
    },
    null,
    remaining,
  );
  a.equal(other.treeAvailable, null);
});
test("declared omissions disable tree, launch and background operations without changing delivery", async () => {
  const { d, run, win } = setup();
  let sends = 0;
  const { info, rpc } = await inspectClient(
    {
      callJson: async (m) => {
        if (m === methods.capabilities)
          return JSON.stringify({
            ...caps,
            features: caps.features.map((f) => ({
              ...f,
              supported: f.name === "windows",
            })),
          });
        if (m === methods.list) return JSON.stringify({ windows: [win] });
        sends++;
        return "{}";
      },
    },
    null,
    remaining,
  );
  a.equal(info.treeAvailable, false);
  for (const method of [methods.act, methods.tree, methods.launch])
    await a.rejects(rpc(method, {}, 200), /UNSUPPORTED/);
  d.rpc = rpc;
  await a.rejects(run({ action: "type", text: "a" }), /UNSUPPORTED/);
  a.equal(sends, 0);
  await rpc(
    methods.keyboard,
    { target: { delivery: "DELIVERY_FOREGROUND" } },
    100,
  );
  a.equal(sends, 1);
});
test("locally rejected key down does not attempt release or mask the original failure", async () => {
  const { d, run, win } = setup();
  let sends = 0;
  const { rpc } = await inspectClient(
    {
      jsonMethods: () => inventory.filter((m) => m !== methods.keyboard),
      callJson: async (m) =>
        m === methods.list
          ? JSON.stringify({ windows: [win] })
          : JSON.stringify(caps),
    },
    null,
    remaining,
  );
  d.rpc = async (m, args, ms) => {
    if (m === methods.keyboard) sends++;
    return rpc(m, args, ms);
  };
  await a.rejects(
    run({
      action: "run",
      steps: [
        { action: "keydown", key: "a", foreground: true },
        { action: "keyup", key: "a", foreground: true },
      ],
    }),
    /UNSUPPORTED/,
  );
  a.equal(sends, 1);
});
test("error details and audit expose only bounded diagnostics with process-local fingerprints", async () => {
  const error = Object.assign(new Error("private text / window name"), {
    tag: "InvalidArgument",
  });
  const f = rpcFault(methods.keyboard, error, 13.3);
  a.equal(f.code, "RPC_FAILED");
  const detail = obj(f.details);
  a.equal(detail.elapsedMs, 13);
  a.equal(detail.category, "InvalidArgument");
  a.match(String(detail.fingerprint), /^[a-f0-9]{16}$/);
  a.equal(
    detail.fingerprint,
    obj(rpcFault(methods.keyboard, error, 40).details).fingerprint,
  );
  a.notEqual(
    detail.fingerprint,
    obj(rpcFault(methods.pointer, error, 40).details).fingerprint,
  );
  a.deepEqual(
    auditRpc(new Fault(f.code, { ...detail, completed: 2, unsafe: "private" })),
    detail,
  );
  a.equal(
    auditRpc(new Fault(f.code, { ...detail, category: "private" })),
    undefined,
  );
  a.doesNotMatch(JSON.stringify(f), /private|window name/);
  a.equal(
    rpcFault(methods.act, Error("stale snapshot"), 0).code,
    "STALE_SNAPSHOT",
  );
  a.equal(
    rpcFault(methods.tree, { tag: "PermissionDenied" }, 0).code,
    "ACCESS_DENIED",
  );
  a.equal(
    rpcFault(methods.list, Error("window not found"), 0).code,
    "TARGET_GONE",
  );
});
test("transport timeout cancels the SDK and malformed responses are sanitized", async () => {
  let signal: AbortSignal | undefined;
  const hung = transport({
    callJson: async (_m, _v, _u, o) => {
      signal = o.signal;
      return new Promise<string>(() => {});
    },
  });
  await a.rejects(
    hung(methods.screenshot, {}, 15),
    (e) =>
      e instanceof Fault &&
      e.code === "RPC_TIMEOUT" &&
      auditRpc(e)?.category === "Timeout",
  );
  a.equal(signal?.aborted, true);
  const bad = transport({ callJson: async () => "private" });
  await a.rejects(
    bad(methods.list, {}, 100),
    (e) =>
      auditRpc(e)?.category === "InvalidResponse" &&
      !JSON.stringify(e).includes("private"),
  );
});
test("explicit pair limitation rejects hold and mixed batches before sending anything", async () => {
  const { win, d, run } = setup();
  const calls: string[] = [];
  const { rpc, info } = await inspectClient(
    {
      jsonMethods: () => [...inventory],
      callJson: async (m) => {
        if (m === methods.capabilities)
          return JSON.stringify({
            ...caps,
            features: caps.features.map((f) =>
              f.name === "background_input"
                ? {
                    ...f,
                    limitation:
                      "pointer/key down-up pairs are not available; use click, drag, press or hotkey",
                  }
                : f,
            ),
          });
        if (m === methods.list) return JSON.stringify({ windows: [win] });
        calls.push(m);
        return JSON.stringify({ report: { delivery: "DELIVERY_FOREGROUND" } });
      },
    },
    "0.31.22",
    remaining,
  );
  a.equal(info.inputPairs, false);
  a.equal(parseCapabilities(caps).inputPairs, null);
  a.doesNotMatch(JSON.stringify(info), /down-up/);
  const hold = { action: "hold", key: "Ctrl", duration: 50, foreground: true };
  d.rpc = rpc;
  const unsupported = (e: unknown) =>
    e instanceof Fault &&
    e.code === "UNSUPPORTED" &&
    obj(e.details).feature === "inputPairs" &&
    obj(e.details).dispatched === false;
  await a.rejects(run(hold), unsupported);
  for (const m of [methods.keyboard, methods.pointer])
    for (const k of ["up", "down"])
      await a.rejects(rpc(m, { [k]: {} }, 500), /UNSUPPORTED/);
  d.inputPairs = info.inputPairs;
  const key = { action: "key", key: "a", foreground: true };
  await a.rejects(
    run({ action: "run", steps: [key, hold] }),
    (e) =>
      unsupported(e) &&
      e instanceof Fault &&
      obj(e.details).step === 2 &&
      obj(e.details).completed === 0,
  );
  a.deepEqual(calls, []);
  a.equal(d.releaseUnconfirmed, false);
  await run(key);
  a.deepEqual(calls, [methods.keyboard]);
});
test("only an explicit typed rejection can skip key cleanup when capabilities are unknown", async () => {
  for (const definitive of [true, false]) {
    const { d, win, run } = setup();
    const actions: string[] = [];
    d.rpc = transport({
      callJson: async (method, data) => {
        if (method === methods.list) return JSON.stringify({ windows: [win] });
        const down = !!JSON.parse(data).down;
        actions.push(down ? "down" : "up");
        if (!down) throw { tag: "Transport" };
        if (definitive) throw { tag: "Unsupported" };
        throw Error("possibly unsupported");
      },
    });
    await a.rejects(
      run({ action: "hold", foreground: true, key: "Ctrl", duration: 20 }),
      (e) => {
        if (!(e instanceof Fault)) return false;
        const detail = obj(e.details);
        return definitive
          ? e.code === "UNSUPPORTED" &&
              detail.inputRejected === true &&
              detail.dispatched === false &&
              detail.rpcDispatched !== false
          : e.code === "RELEASE_UNCONFIRMED" &&
              detail.causeCode === "UNSUPPORTED" &&
              detail.releaseCode === "RPC_FAILED" &&
              detail.dispatched === null;
      },
    );
    a.equal(d.releaseUnconfirmed, !definitive);
    a.deepEqual(actions, definitive ? ["down"] : ["down", "up"]);
  }
});
