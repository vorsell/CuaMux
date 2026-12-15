import { test } from "node:test";
import a from "node:assert/strict";
import { cfg } from "../src/backend.ts";
import { Accessibility, validateAccessibility } from "../src/accessibility.ts";
import { Desktop, describe } from "../src/desktop.ts";
import { Fault, type Obj } from "../src/core.ts";
import { setup } from "./fixture.ts";
const end = () => Date.now() + 5000;
const windowInfo = describe(setup().win);
const view = { win: windowInfo, current: async () => windowInfo };
const c = cfg.accessibility;
const data = (args: Obj, id = "1") => ({
  window: args.window,
  snapshotId: id,
  nodes: [{ elementId: "0", role: "button", name: "Private" }],
});
test("probe after binding only, shared by application and class, no raw content", async () => {
  const { win } = setup();
  let count = 0;
  const d = new Desktop(
    async (method, args, ms) => {
      if (method.endsWith("ListWindows")) return { windows: [win] };
      a.equal(method, "AccessibilityService/GetTree");
      a.deepEqual(args.window, win.ref);
      a.equal(args.maxNodes, c.probeMaxNodes);
      a.ok(ms <= c.probeTimeoutMs);
      count++;
      return data(args);
    },
    undefined,
    cfg,
  );
  const ws = await d.windows(end());
  const t = d.bind(ws, { target: "Test" });
  a.equal(count, 0);
  const [one, two] = await Promise.all([
    d.probeBound(t, end()),
    d.probeBound({ ...t, pid: 15, id: "other" }, end()),
  ]);
  a.equal(count, 1);
  a.equal(one?.status, "available");
  a.equal(two?.cached, true);
  a.equal(one?.source, "probe");
  a.equal(two?.source, "shared");
  a.ok(!JSON.stringify(one).includes("Private"));
  a.equal((await d.probeBound(t, end()))?.cached, true);
  a.equal(count, 1);
  await d.probeBound({ ...t, app: "another.exe" }, end());
  a.equal(count, 2);
});
test("busy, timeout, access denied, empty and unsupported probes are nonfatal", async (ctx) => {
  const { s } = setup(),
    t = s.target!;
  ctx.mock.timers.enable({ apis: ["Date"], now: 1700000000000 });
  for (const [code, status] of [
    ["RPC_TIMEOUT", "timeout"],
    ["ACCESS_DENIED", "access_denied"],
    ["UNSUPPORTED", "unsupported"],
    ["TARGET_BUSY", "unknown"],
    ["empty", "empty"],
  ]) {
    const ax = new Accessibility(c, async (_m, args) => {
      if (code === "empty") return { window: args.window, snapshotId: "s" };
      throw new Fault(code);
    });
    a.equal((await ax.probe(t, "app", end(), "auto")).status, status);
    a.equal((await ax.probe(t, "app", end(), "info")).cached, true);
    ctx.mock.timers.tick(31000);
    a.equal(
      (await ax.probe(t, "app", end(), "info")).cached,
      status === "unsupported",
    );
  }
  const ax = new Accessibility(
    { ...c, probeOnAcquire: false },
    async (_m, args) => data(args),
  );
  a.equal((await ax.probe(t, "app", end(), "auto")).status, "unknown");
  a.equal((await ax.probe(t, "app", end(), "manual")).status, "available");
  a.throws(
    () => validateAccessibility({ ...c, probeMaxDepth: 100 }),
    /BAD_NUMBER/,
  );
});
test("snapshots are lease-local, refresh changes identity, expiry cannot fetch a different page", async (ctx) => {
  ctx.mock.timers.enable({ apis: ["Date"], now: 1700000000000 });
  const { s } = setup(),
    t = s.target!;
  let calls = 0;
  const ax = new Accessibility(c, async (_m, args) =>
    data(args, String(++calls)),
  );
  const read = (q: Obj) => ax.read(s, t, "app", q, end(), view);
  const first = await read({ action: "tree" });
  const q = { action: "element", snapshotId: first.snapshotId, id: 0 };
  await read(q);
  a.equal(calls, 1);
  await a.rejects(
    ax.read({ ...s, owner: "other" }, t, "app", q, end(), view),
    /STALE_SNAPSHOT/,
  );
  await read({ action: "find", refresh: true });
  a.equal((await read(q)).snapshotId, first.snapshotId);
  ctx.mock.timers.tick(c.cacheSeconds * 1000);
  await a.rejects(read({ action: "tree", offset: 1 }), /STALE_SNAPSHOT/);
  a.equal(calls, 2);
  const last = await read({ action: "tree" });
  ax.sweep(new Map());
  await a.rejects(
    read({ ...q, snapshotId: last.snapshotId }),
    /STALE_SNAPSHOT/,
  );
});
test("cache budgets protect current snapshots and reject mismatched windows", async () => {
  const { s } = setup(),
    t = s.target!;
  const ax = new Accessibility(
    { ...c, cacheMiB: 1, snapshotMiB: 1 },
    async (_m, args) => ({
      ...data(args),
      nodes: [{ elementId: "1", name: "x".repeat(300000) }],
    }),
  );
  await ax.read(s, t, "app", { action: "tree" }, end(), view);
  await a.rejects(
    ax.read({ ...s }, t, "app", { action: "tree" }, end(), view),
    /SNAPSHOT_CACHE_FULL/,
  );
  await ax.read(s, t, "app", { action: "element", id: 1 }, end(), view);
  await ax.read(s, t, "app", { action: "tree", refresh: true }, end(), view);
  const wrong = new Accessibility(c, async () =>
    data({ window: { id: "foreground", epoch: t.epoch } }),
  );
  await a.rejects(
    wrong.read(s, t, "app", { action: "tree" }, end(), view),
    /TARGET_GONE/,
  );
  const large = new Accessibility(
    { ...c, snapshotMiB: 1 },
    async (_m, args) => ({
      ...data(args),
      nodes: [{ elementId: "1", name: "x".repeat(600000) }],
    }),
  );
  await a.rejects(
    large.read(s, t, "app", { action: "tree" }, end(), view),
    /TREE_TOO_LARGE/,
  );
});
test("read-only batch reuses the snapshot, input invalidates it for all sessions even on failure", async () => {
  const { s, win } = setup();
  let count = 0;
  const d = new Desktop(
    async (method, args) => {
      if (method.endsWith("ListWindows")) return { windows: [win] };
      if (method.endsWith("/GetTree")) return data(args, String(++count));
      throw new Fault("RPC_TIMEOUT");
    },
    undefined,
    cfg,
  );
  const run = (q: Obj) => d.execute(s, q, end());
  const batch = (await run({
    action: "run",
    steps: [
      { action: "tree" },
      { action: "find", name: "Private" },
      { action: "element", id: "0" },
    ],
  })) as Obj[];
  a.equal(batch.length, 3);
  a.equal(count, 1);
  await run({ action: "info" });
  a.equal(count, 1);
  await a.rejects(
    d.execute({ ...s }, { action: "scroll", x: 5, y: 5, dy: 1 }, end()),
    /RPC_TIMEOUT/,
  );
  await a.rejects(run({ action: "element", id: "0" }), /STALE_SNAPSHOT/);
  await a.rejects(
    run({
      action: "run",
      steps: [{ action: "tree" }, { action: "find", count: -1 }],
    }),
    /BAD_NUMBER/,
  );
  a.equal(count, 1);
});
