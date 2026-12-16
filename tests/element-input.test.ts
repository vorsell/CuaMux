import { test } from "node:test";
import a from "node:assert/strict";
import { cfg } from "../src/backend.ts";
import { Desktop } from "../src/desktop.ts";
import { Fault, type Obj } from "../src/core.ts";
import { setup } from "./fixture.ts";

function fixture() {
  const { s, win } = setup();
  let sequence = 0;
  const calls: Obj[] = [];
  const behavior = { fail: false, violate: false };
  const d = new Desktop(
    async (method, args) => {
      if (method.endsWith("ListWindows")) return { windows: [win] };
      if (method === "AccessibilityService/GetTree")
        return {
          window: args.window,
          snapshotId: "snap" + ++sequence,
          nodes: [
            { elementId: "0", role: "button", name: "Go" },
            { elementId: "1", role: "text_field", name: "Edit" },
            { elementId: "2", states: ["disabled"] },
          ],
        };
      a.equal(method, "AccessibilityService/Act");
      calls.push(args);
      if (behavior.fail) throw new Fault("RPC_TIMEOUT");
      return {
        report: {
          delivery: args.delivery,
          pointerMoved: behavior.violate,
          detail: "internal " + args.value,
        },
      };
    },
    undefined,
    cfg,
  );
  const run = (q: Obj, session = s) => d.execute(session, q, Date.now() + 3000);
  return { s, win, calls, behavior, run };
}
const clickTemplate = { action: "click", snapshotId: "snap1", id: 0 };
const setTemplate = {
  action: "set",
  snapshotId: "snap2",
  id: "1",
  value: "验证",
};

test("element press and replace value use TC refs only and consume the snapshot", async () => {
  const { run, calls } = fixture();
  const click = {
    ...clickTemplate,
    snapshotId: ((await run({ action: "tree" })) as Obj).snapshotId,
  };
  const response = (await run(click)) as Obj;
  a.equal(response.verified, false);
  a.deepEqual(calls[0], {
    element: { snapshotId: "snap1", elementId: "0" },
    action: "ACCESSIBILITY_ACTION_PRESS",
    delivery: "DELIVERY_BACKGROUND",
  });
  await a.rejects(run(click), /STALE_SNAPSHOT/);
  const set = {
    ...setTemplate,
    snapshotId: ((await run({ action: "find", name: "Edit" })) as Obj)
      .snapshotId,
  };
  const rows = (await run({
    action: "run",
    steps: [{ action: "find", name: "Edit" }, set],
  })) as Obj[];
  a.ok(!JSON.stringify(rows[1]).includes(set.value));
  a.deepEqual(calls[1], {
    element: { snapshotId: "snap2", elementId: "1" },
    action: "ACCESSIBILITY_ACTION_SET_VALUE",
    value: set.value,
    delivery: "DELIVERY_BACKGROUND",
  });
  a.equal(calls.length, 2);
});
test("no replay after timeout or delivery anomaly and no coordinate fallback", async () => {
  const { run, calls, behavior } = fixture();
  const click = {
    ...clickTemplate,
    snapshotId: ((await run({ action: "tree" })) as Obj).snapshotId,
  };
  behavior.fail = true;
  await a.rejects(run(click), /RPC_TIMEOUT/);
  await a.rejects(run(click), /STALE_SNAPSHOT/);
  a.equal(calls.length, 1);
  behavior.fail = false;
  behavior.violate = true;
  const set = {
    ...setTemplate,
    snapshotId: ((await run({ action: "tree" })) as Obj).snapshotId,
  };
  await a.rejects(run({ ...set, value: "" }), /BACKGROUND_VIOLATION/);
  a.equal(calls.length, 2);
  a.equal(calls[1].value, "");
});
test("another reader or a forced probe supersedes action rights but not cached pages", async () => {
  const { s, run, calls } = fixture();
  const click = {
    ...clickTemplate,
    snapshotId: ((await run({ action: "tree" })) as Obj).snapshotId,
  };
  const other = { ...s, id: "second", owner: "second" };
  await a.rejects(run(click, other), /STALE_SNAPSHOT/);
  const set = {
    ...setTemplate,
    snapshotId: ((await run({ action: "tree" }, other)) as Obj).snapshotId,
  };
  await run({ action: "element", snapshotId: click.snapshotId, id: 0 });
  await a.rejects(run(click), /STALE_SNAPSHOT/);
  await run({ action: "info", forceProbe: true });
  await a.rejects(run(set, other), /STALE_SNAPSHOT/);
  a.equal(calls.length, 0);
});
test("reject conflicting inputs, missing fields and retries before a batch starts", async () => {
  const { run, calls } = fixture();
  const click = clickTemplate,
    set = setTemplate;
  for (const bad of [
    { ...click, x: 1, y: 2 },
    { ...click, modifiers: ["ctrl"] },
    { ...click, retries: 1 },
    { ...click, snapshotId: undefined },
    { ...set, id: undefined },
    { ...set, value: undefined },
    { ...set, value: "a\0b" },
    { ...set, value: "x".repeat(8193) },
  ]) {
    await a.rejects(
      run({ action: "run", steps: [{ action: "tree" }, click, bad] }),
      /BAD_ELEMENT_ACTION|BAD_STRING|RETRY_NOT_SAFE|SNAPSHOT_REQUIRED|ELEMENT_REQUIRED|VALUE_REQUIRED/,
    );
  }
  a.equal(calls.length, 0);
});
test("expired, disabled, changed and unfocused targets never receive an action", async (ctx) => {
  ctx.mock.timers.enable({ apis: ["Date"], now: 1700000000000 });
  const { run, win, calls } = fixture();
  const click = {
    ...clickTemplate,
    snapshotId: ((await run({ action: "tree" })) as Obj).snapshotId,
  };
  await a.rejects(run({ ...click, id: "bad" }), /ELEMENT_NOT_FOUND/);
  await a.rejects(run({ ...click, id: 2 }), /ELEMENT_DISABLED/);
  win.focused = false;
  await a.rejects(run({ ...click, foreground: true }), /FOCUS_REQUIRED/);
  ctx.mock.timers.tick(cfg.accessibility.cacheSeconds * 1000);
  await a.rejects(run(click), /STALE_SNAPSHOT/);
  const set = {
    ...setTemplate,
    snapshotId: ((await run({ action: "tree" })) as Obj).snapshotId,
  };
  win.ref.epoch = "3";
  await a.rejects(run(set), /TARGET_GONE/);
  a.equal(calls.length, 0);
});
