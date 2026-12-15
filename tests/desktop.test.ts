import { strict as a } from "node:assert";
import { test } from "node:test";
import type { Obj } from "../src/core.ts";
import { setup } from "./fixture.ts";
import { resolve, describe } from "../src/desktop.ts";

test("never select an ambiguous target or reuse an old window", async () => {
  const { win, run } = setup();
  a.throws(
    () => resolve([describe(win), describe(win)], { pid: 12 }),
    /AMBIGUOUS/,
  );
  win.ref.epoch = "3";
  await a.rejects(run({ action: "info" }), /TARGET_GONE/);
});
test("minimized, out-of-bounds, foreground and held-key guards", async () => {
  const { win, calls, run } = setup();
  await a.rejects(run({ action: "move", x: 0, y: 0 }), /FOREGROUND_REQUIRED/);
  await a.rejects(
    run({ action: "keydown", key: "A", foreground: true }),
    /BATCH/,
  );
  await a.rejects(run({ action: "click", x: 800, y: 0 }), /OUT_OF_BOUNDS/);
  win.focused = false;
  await a.rejects(
    run({ action: "key", key: "A", foreground: true }),
    /FOCUS_REQUIRED/,
  );
  win.state = "WINDOW_STATE_MINIMIZED";
  for (const action of ["click", "key", "shot"])
    await a.rejects(run({ action }), /NOT_VISIBLE/);
  a.equal(calls.length, 0);
});

test("map a scaled region; invalidate frame after input", async () => {
  const { run, s, calls } = setup();
  await run({ action: "shot", region: [40, 30, 200, 100] });
  const q = {
    action: "right",
    x: 50,
    y: 25,
    space: "screenshot",
    frame: s.frame?.id,
  };
  await run(q);
  a.deepEqual(calls[1].args.click, {
    position: { x: 141, y: 81 },
    count: 1,
    button: "MOUSE_BUTTON_RIGHT",
    modifiers: [],
  });
  await a.rejects(run(q), /STALE_FRAME/);
});
test("deny stale geometry before dispatch", async () => {
  const { win, s, run } = setup();
  await run({ action: "shot" });
  win.bounds.x++;
  await a.rejects(
    run({
      action: "click",
      space: "screenshot",
      frame: s.frame?.id,
      x: 0,
      y: 0,
    }),
    /STALE_FRAME/,
  );
});
test("do not resend failed input and release held keys", async () => {
  const { run, calls } = setup();
  await a.rejects(
    run({
      action: "run",
      steps: [
        { action: "keydown", foreground: true, key: "Shift" },
        { action: "key", key: "F1", count: 4 },
        { action: "key", key: "A" },
      ],
    }),
    /STEP_FAILED/,
  );
  a.equal(calls.length, 3);
  a.ok(calls[0].args.down);
  a.ok(calls[2].args.up);
});
test("conditions skip nonmatching actions and retry never repeats clicks", async () => {
  const { run, calls } = setup();
  const result = await run({
    action: "run",
    steps: [
      { action: "right", x: 1, y: 2, when: { focused: false } },
      { action: "info" },
    ],
  });
  a.ok(Array.isArray(result) && result[0].skipped);
  await a.rejects(
    run({ action: "click", x: 10, y: 10, retries: 1 }),
    /RETRY_NOT_SAFE/,
  );
  a.equal(calls.length, 0);
});
test("window-space conversion, explicit background keyboard and pointer requests", async () => {
  const { run, calls } = setup();
  await run({ action: "click", x: -95, y: 37, space: "screen" });
  await run({ action: "key", key: "Escape" });
  await run({ action: "drag", x: 0, y: 0, x2: 1, y2: 1, space: "normalized" });
  a.deepEqual((calls[0].args.click as Obj).position, { x: 5, y: 7 });
  a.deepEqual((calls[1].args.press as Obj).key, { named: "KEY_ESCAPE" });
  a.deepEqual((calls[2].args.drag as Obj).to, { x: 799, y: 599 });
  for (const c of calls)
    a.equal((c.args.target as Obj).delivery, "DELIVERY_BACKGROUND");
});
