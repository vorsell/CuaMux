import { strict as a } from "node:assert";
import { test } from "node:test";
import type { Obj } from "../src/core.ts";
import { Desktop } from "../src/desktop.ts";
import { setup } from "./fixture.ts";
import {
  defaults as waitDefaults,
  requestSeconds,
  waitSeconds,
} from "../src/wait.ts";

test("non-mutating wait and bounded timeout", async () => {
  const { run } = setup();
  await run({ action: "wait-stable", samples: 2, interval: 100 });
  await a.rejects(run({ action: "wait", ms: 9000 }), /TIMEOUT/);
});
const guarded = {
  action: "click",
  x: 5,
  y: 5,
  waitForFocus: true,
  waitForPointerInside: true,
  interval: 100,
};
test("waits poll a single native handle; only fresh TC validation authorizes one delivery", async () => {
  let reads = 0;
  const { calls, run, stats } = setup({
    bind: (w) => ({
      verify: () => true,
      read: () => ({ ...w, focused: ++reads >= 2, pointerInside: reads >= 3 }),
      change: async () => a.fail(),
    }),
  });
  await run(guarded);
  a.equal(stats.lists, 2);
  a.ok(reads >= 6);
  a.equal(calls.length, 1);
  a.equal((calls[0].args.target as Obj).delivery, "DELIVERY_BACKGROUND");
});
test("a new wait never steals foreground while polling or dispatches after abort", async () => {
  const { win, calls, d, s } = setup();
  win.focused = false;
  const ctl = new AbortController();
  const pending = d.execute(
    s,
    { action: "key", key: "a", foreground: true, waitForFocus: true },
    Date.now() + 2000,
    ctl.signal,
  );
  a.equal(d.locks.held.has("foreground"), false);
  ctl.abort();
  await a.rejects(pending, /CLIENT_DISCONNECTED/);
  a.equal(calls.length, 0);
});
test("timeout cancels the batch and preserves the failed step and no-dispatch evidence", async () => {
  const { win, calls, d, s } = setup();
  win.focused = false;
  await a.rejects(
    d.execute(
      s,
      {
        action: "run",
        steps: [
          { action: "info" },
          { action: "click", x: 1, y: 1, waitForFocus: true },
          { action: "key", key: "b" },
        ],
      },
      Date.now() + 150,
    ),
    (error: Error) => {
      a.partialDeepStrictEqual(
        { ...error },
        {
          code: "WAIT_TIMEOUT",
          details: {
            step: 2,
            completed: 1,
            dispatched: false,
            unmet: ["focus"],
          },
        },
      );
      return true;
    },
  );
  a.equal(calls.length, 0);
});
test("reject layout drift, never replay input", async () => {
  let reads = 0;
  const { calls, run } = setup({
    bind: (w) => ({
      verify: () => true,
      read: () => ({
        ...w,
        focused: false,
        pointerInside: true,
        bounds: { ...w.bounds, x: w.bounds.x + reads++ },
      }),
      change: async () => a.fail(),
    }),
  });
  await a.rejects(run(guarded), /WINDOW_CHANGED/);
  a.equal(calls.length, 0);
});
test("native verification, confirmation, unavailable path and delivery semantics", async () => {
  const { run, calls } = setup();
  await a.rejects(run(guarded), /NATIVE_HANDLE_UNAVAILABLE/);
  await a.rejects(
    run({ action: "close", foreground: true }),
    /CONFIRM_REQUIRED/,
  );
  await a.rejects(run({ action: "maximize", foreground: true }), /UNSUPPORTED/);
  await a.rejects(
    run({ action: "run", steps: [guarded], waitForFocus: true }),
    /BAD_WAIT_ACTION/,
  );
  await a.rejects(
    run({ action: "shot", waitForFocus: true }),
    /BAD_WAIT_ACTION/,
  );
  a.equal(calls.length, 0);
  const events: string[] = [];
  let valid = true;
  const native = setup({
    bind: (w) => ({
      verify: () => valid,
      read: () => ({ ...w, pointerInside: true }),
      change: async (action) => {
        events.push(action);
        return { verified: true };
      },
    }),
  });
  for (const action of [
    "restore",
    "maximize",
    "minimize",
    "move-window",
    "resize",
    "close",
  ])
    await native.run({ action, foreground: true, confirm: true });
  valid = false;
  await a.rejects(
    native.run({ action: "close", foreground: true, confirm: true }),
    /NATIVE_HANDLE_UNAVAILABLE/,
  );
  a.equal(events.length, 6);
  a.equal(native.calls.length, 0);
});
test("wait requests can exceed the ordinary request budget, but not the configured ceiling", () => {
  const cfg = { ...waitDefaults, requestSeconds: 60 };
  const click = {
    action: "click",
    waitForFocus: true,
    waitForPointerInside: true,
    waitTimeout: 300,
  };
  a.equal(waitSeconds({ action: "wait-focus" }, cfg), 10);
  a.equal(requestSeconds({ action: "info" }, cfg), 60);
  a.throws(
    () => requestSeconds({ action: "info", timeout: 61 }, cfg),
    /BAD_NUMBER/,
  );
  a.equal(requestSeconds({ ...click, waitTimeout: 120 }, cfg), 120);
  a.equal(requestSeconds(click, cfg), 300);
  a.equal(waitSeconds(click, cfg), 300);
  a.equal(requestSeconds({ ...click, timeout: 7 }, cfg), 7);
  a.equal(requestSeconds({ action: "run", steps: [click, click] }, cfg), 300);
  a.equal(
    requestSeconds({ action: "run", steps: [click, click], timeout: 30 }, cfg),
    30,
  );
  for (const action of [
    "wait-focus",
    "wait-pointer-inside",
    "wait-window",
    "wait-change",
    "wait-stable",
    "acquire",
    "target",
  ])
    a.throws(() => requestSeconds({ action, timeout: 999, wait: true }, cfg), {
      code: "WAIT_LIMIT_EXCEEDED",
      details: {
        requestedSeconds: 999,
        maxWaitSeconds: 300,
        dispatched: false,
      },
    });
  a.equal(requestSeconds({ action: "wait", ms: 300000 }, cfg), 300);
  a.throws(
    () =>
      requestSeconds(
        { action: "run", steps: [click, { action: "wait", ms: 300001 }] },
        cfg,
      ),
    /WAIT_LIMIT_EXCEEDED/,
  );
});
test("smaller cap limits implicit waits and never sends an input", async () => {
  const { win, calls, d, s } = setup();
  win.focused = false;
  const cfg = { ...waitDefaults, requestSeconds: 60, maxWaitSeconds: 1 };
  const q = { action: "key", key: "a", waitForFocus: true };
  a.equal(waitSeconds({ action: "wait-focus" }, cfg), 1);
  a.equal(requestSeconds(q, cfg), 1);
  a.equal(requestSeconds({ action: "info" }, cfg), 60);
  const manager = new Desktop(d.rpc, undefined, cfg);
  await a.rejects(manager.execute(s, q, Date.now() + 5000), (e: Error) => {
    a.partialDeepStrictEqual(
      { ...e },
      {
        code: "WAIT_TIMEOUT",
        details: { dispatched: false, maxWaitSeconds: 1 },
      },
    );
    return true;
  });
  a.equal(calls.length, 0);
});
test("reject every excessive explicit wait even when a shorter deadline applies", () => {
  const cfg = { ...waitDefaults, requestSeconds: 60 };
  for (const q of [
    { action: "key", waitForFocus: true, waitTimeout: 9999, timeout: 2 },
    { action: "wait-window", waitTimeout: 2, timeout: 9999 },
    { action: "run", timeout: 9999, steps: [{ action: "wait-focus" }] },
    { action: "wait", ms: 9999000 },
  ])
    a.throws(() => requestSeconds(q, cfg), {
      code: "WAIT_LIMIT_EXCEEDED",
      details: {
        requestedSeconds: 9999,
        maxWaitSeconds: 300,
        dispatched: false,
      },
    });
  a.throws(
    () =>
      requestSeconds(
        { action: "wait-focus", timeout: 8 },
        { ...cfg, maxWaitSeconds: 7 },
      ),
    {
      code: "WAIT_LIMIT_EXCEEDED",
      details: { requestedSeconds: 8, maxWaitSeconds: 7, dispatched: false },
    },
  );
});
test("an excessive wait in step 2 rejects the whole workflow before step 1", async () => {
  const { calls, stats, run } = setup();
  const q = {
    action: "run",
    steps: [
      { action: "click", x: 4, y: 4 },
      { action: "key", key: "a", waitForFocus: true, waitTimeout: 301 },
    ],
  };
  const failure = {
    code: "WAIT_LIMIT_EXCEEDED",
    details: {
      requestedSeconds: 301,
      maxWaitSeconds: 300,
      dispatched: false,
      step: 2,
      completed: 0,
    },
  };
  a.throws(
    () => requestSeconds(q, { ...waitDefaults, requestSeconds: 60 }),
    failure,
  );
  await a.rejects(run(q), failure);
  a.equal(calls.length, 0);
  a.equal(stats.lists, 0);
});
