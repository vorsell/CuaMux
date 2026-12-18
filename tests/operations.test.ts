import assert from "node:assert/strict";
import test from "node:test";
import { readFileSync } from "node:fs";
import { setImmediate as next } from "node:timers/promises";
import { cfg } from "../src/backend.ts";
import { Fault, secret, type Obj } from "../src/core.ts";
import { Control } from "../src/manager/control.ts";
import { Requests } from "../src/manager/requests.ts";
import { guardPanel } from "../src/manager/gui.ts";
import { chord, hotkeyCoverage } from "../src/manager/hotkey.ts";
import {
  RunGate,
  markSent,
  stepStart,
  stepFinished,
  validateOperations,
} from "../src/manager/stop.ts";
import { Schedules } from "../src/manager/schedule.ts";
import { TaskQueue } from "../src/manager/queue.ts";
import { setup, defaults, deferred } from "./fixture.ts";

const A = {
  owner: defaults.owner,
  context: defaults.context,
  actor: secret(),
  peer: 42,
};
const B = { ...A, actor: secret(), owner: "b".repeat(64) };
const signal = new AbortController().signal;
test("configuration, shortcut modifiers and duplicate/reserved keys", () => {
  validateOperations(cfg);
  for (const language of ["fr", null])
    assert.throws(
      () =>
        validateOperations({
          ...cfg,
          gui: { ...cfg.gui, language },
        } as typeof cfg),
      /BAD_GUI_CONFIG/,
    );
  assert.deepEqual(chord("ctrl + Alt + F10"), ["121", "3"]);
  assert.deepEqual(chord("Win+Shift+B"), ["66", "12"]);
  assert.deepEqual(chord("F10"), ["121", "0"]);
  for (const key of ["A", "F12", "Ctrl+Ctrl+A", "Alt+F12", "Alt+F25", "no+F2"])
    assert.throws(() => chord(key), /BAD_HOTKEY/);
});
test("every panel label has Chinese and English text", () => {
  const words = JSON.parse(readFileSync("gui/strings.json", "utf8"));
  for (const value of Object.values(words) as Obj[])
    assert.ok(value.zh && value.en);
  for (const f of ["Panel", "Views", "Sessions", "Permissions", "Settings"]) {
    const source = readFileSync("gui/" + f + ".cs", "utf8");
    for (const [, k] of source.matchAll(
      /\b(?:B|T|L|Check|Choice|Number|Details|Page|Grid|MenuItem)\((?:menu,)?"(\w+)"/g,
    ))
      assert(words[k!], k);
  }
});
test("deny and read-only self policies protect the panel, confirmation always locks out automated input", () => {
  assert.throws(
    () => guardPanel("deny", 2, 3, false, 2, false),
    /GUI_PROTECTED/,
  );
  guardPanel("readOnly", 2, 2, false, 2, false);
  assert.throws(
    () => guardPanel("readOnly", 2, 2, false, 2, true),
    /GUI_PROTECTED/,
  );
  guardPanel("allow", 2, 2, false, 2, true);
  assert.throws(
    () => guardPanel("allow", 2, 2, true, 2, true),
    /GUI_CONFIRMATION_ACTIVE/,
  );
  guardPanel("deny", 2, 3, false, 3, true);
});
test("dialog policy cannot be confirmed by an ordinary client, even after UI exit", async () => {
  const requests = new Requests(cfg.requests);
  requests.dialog = true;
  const ticket = requests.create(A, "control", {});
  assert.equal(ticket.mode, "dialog");
  await assert.rejects(
    requests.activate(ticket, async () => 1),
    /DIALOG_REQUIRED/,
  );
  requests.dialog = false;
  await assert.rejects(
    requests.activate(ticket, async () => 1),
    /DIALOG_UNAVAILABLE/,
  );
  await requests.activate(ticket, async () => 1, true);
  await assert.rejects(
    requests.activate(ticket, async () => 1, true),
    /REQUEST_CLOSED/,
  );
});
test("delegation narrows to a single session and can be transferred or reclaimed", () => {
  const { s } = setup(),
    control = new Control(cfg.management, new Map([[s.id, s]]));
  const a = {
    ...A,
    proof: control.issue(A, undefined, "manager", {
      role: "read",
      limit: s.id,
    }),
  };
  control.require(a, "read", s.id);
  assert.throws(() => control.require(a, "read"), /CONTROL_REQUIRED/);
  assert.throws(() => control.require(a, "sessions", s.id), /CONTROL_REQUIRED/);
  const before = control.generation(a);
  control.restrict("sessions", s.id);
  assert.notEqual(control.generation(a), before);
  control.require(a, "sessions", s.id);
  assert.throws(() => control.require(a), /CONTROL_REQUIRED/);
  const b = {
    ...B,
    proof: control.issue(B, undefined, "manager", { role: "runtime" }),
  };
  assert(!control.owns(a));
  control.require(b);
  control.reclaim();
  assert(!control.owns(b));
});
test("afterStep stops the next step even on immediate resume; finish drains accepted jobs", async () => {
  const gate = new RunGate(cfg),
    go = deferred();
  const action = gate.run(
    { action: "run", steps: [{}, {}] },
    signal,
    async () => {
      stepStart();
      markSent();
      await go.promise;
      stepFinished();
      stepStart();
    },
  );
  gate.pause();
  gate.resume();
  go.resolve();
  await assert.rejects(action, /PAUSED_AFTER_STEP/);
  assert.equal(gate.status().completed, 1);
  assert.equal(gate.status().cancelled, 1);
  gate.pause("finish", true);
  assert.throws(() => gate.ensure("session", true), /NOT_ACCEPTING/);
  await gate.run({ action: "info" }, signal, async () => 1, undefined, true);
});
test("emergency wakes a wait, releases held keys, blocks resume while active and never replays", async () => {
  const { s, d, calls } = setup(),
    gate = new RunGate(cfg);
  const batch = {
    action: "run",
    steps: [
      { action: "keydown", key: "a", foreground: true },
      { action: "wait", ms: 2000 },
      { action: "keyup", key: "a", foreground: true },
    ],
  };
  const work = gate.run(batch, signal, (inner) =>
    d.execute(s, batch, Date.now() + 5000, inner),
  );
  await next();
  assert.equal(calls.length, 1);
  gate.halt();
  gate.halt();
  assert.throws(() => gate.resume(), /INPUT_RELEASE_PENDING/);
  await assert.rejects(work, /OPERATION_CANCELLED/);
  assert.equal(calls.length, 2);
  assert.throws(() => gate.ensure(), /EMERGENCY_STOPPED/);
  gate.resume();
  assert.equal(calls.length, 2);
});
test("unconfirmed delivery is distinct from a cancelled command", async () => {
  const gate = new RunGate(cfg);
  await assert.rejects(
    gate.run({ action: "click" }, signal, async () => {
      markSent();
      gate.halt();
      throw new Fault("NETWORK");
    }),
    /OUTCOME_UNKNOWN/,
  );
  assert.equal(gate.status().unknown, 1);
  assert.equal(gate.status().cancelled, 0);
});
test("fixed and idle schedules stay independent across activity, cancellation and sleep", () => {
  let now = 100;
  const t = new Schedules(() => now);
  t.set({ afterSeconds: 60 }, 0);
  t.set({ idleSeconds: 5, elevated: true }, 1);
  now += 4000;
  t.activity(true);
  now += 2000;
  assert.deepEqual(t.due(1, 1, false, false), []);
  now += 3000;
  assert.deepEqual(t.due(1, 1, false, false), ["elevated"]);
  now += 100000;
  assert.deepEqual(t.due(1, 0, true, false), ["manager"]);
  t.set({ idleSeconds: 1, whenNoSessions: true }, 1);
  assert.equal(t.status()[0]?.remainingSeconds, null);
  now += 2000;
  t.due(0, 0, false, false);
  now += 500;
  t.due(1, 0, false, false);
  assert.equal(t.status()[0]?.remainingSeconds, null);
  assert.equal(t.set({ cancel: true }, 1).cancelled, true);
  assert.throws(() => t.set({ at: "24:11" }, 0), /BAD_STOP_TIME/);
  t.set({ at: "00:00" }, 0);
  assert.ok(t.status()[0]!.deadline! > now);
});
function queueFixture() {
  let now = 100,
    ok = true,
    ran = 0,
    x = 1;
  const gate = new RunGate(cfg, () => now);
  const queue = new TaskQueue(
    { ...cfg.queue, maxTotal: 2, maxPerSession: 2 },
    gate,
    () => {},
    () => now,
  );
  const { d, s } = setup({
    bind: (w) => ({
      identity: "one",
      verify: () => true,
      read: () => ({ ...w, bounds: { ...w.bounds, x } }),
      change: async () => ({}),
    }),
  });
  const submit = (
    q: Obj = { action: "info" },
    run: () => Promise<unknown> = async () => ++ran,
  ) => queue.submit(q, A, s, d, { run, valid: () => ok }).taskId;
  const read = (taskId: string) =>
    queue.query({ op: "status", taskId }, A) as Obj;
  return {
    d,
    s,
    gate,
    queue,
    submit,
    read,
    advance: (ms: number) => {
      now += ms;
    },
    revoke: () => {
      ok = false;
    },
    move: () => x++,
    ran: () => ran,
  };
}
test("queue clears expired capacity, isolates caller and context and drops ended scopes", () => {
  const f = queueFixture();
  f.gate.pause();
  const first = f.submit({ action: "info", queueTtlSeconds: 1 }),
    second = f.submit();
  assert.throws(() => f.submit(), /QUEUE_FULL/);
  f.advance(1000);
  f.submit();
  assert.equal(f.read(first).state, "expired");
  for (const c of [B, { ...A, context: "other" }])
    assert.throws(
      () => f.queue.query({ op: "status", taskId: second }, c),
      /TASK_NOT_FOUND/,
    );
  f.queue.query({ op: "cancel", taskId: second }, A);
  assert.equal(f.read(second).state, "cancelled");
  f.revoke();
  f.queue.pump();
  assert(!f.queue.pending);
  assert.throws(() => f.read(second), /TASK_NOT_FOUND/);
  assert.equal(f.ran(), 0);
});
test("pending clicks reserve the owner without taking a lock and never run on plain resume", async () => {
  const f = queueFixture();
  f.gate.pause();
  const id = f.submit({ action: "click", x: 1, y: 1 });
  assert.equal(f.d.locks.held.size, 0);
  assert.throws(() => f.d.checkAccess(f.s.target!, B.owner), /TARGET_BUSY/);
  const other = { ...f.s, id: "b", owner: B.owner };
  for (const step of [
    { action: "click", id: 1, snapshotId: "snap" },
    { action: "right" },
    { action: "down", foreground: true },
  ]) {
    assert.throws(
      () =>
        f.queue.submit(
          { action: "run", steps: [{ action: "info" }, step] },
          B,
          other,
          f.d,
          { run: async () => 0, valid: () => true },
        ),
      /TARGET_BUSY/,
    );
  }
  f.gate.resume();
  f.queue.pump();
  assert.equal(f.read(id).needsResume, true);
  f.queue.allowInput();
  f.queue.pump();
  await next();
  assert.equal(f.read(id).result, 1);
  f.d.checkAccess(f.s.target!, B.owner);
});
test("moved window, cancellation and expiration cannot cause late input", async () => {
  const f = queueFixture();
  const id = f.submit({ action: "click" });
  f.move();
  f.queue.pump();
  await next();
  assert.equal(f.read(id).error, "QUEUE_TARGET_CHANGED");
  assert.equal(f.ran(), 0);
  const task = f.submit({ action: "double", queueTtlSeconds: 1 });
  f.advance(1000);
  f.queue.pump();
  assert.equal(f.read(task).state, "expired");
  f.d.checkAccess(f.s.target!, B.owner);
  const cancelled = f.submit({ action: "middle" });
  f.queue.cancelAll("EMERGENCY_STOPPED");
  f.queue.pump();
  assert.equal(f.read(cancelled).state, "cancelled");
  assert.equal(f.ran(), 0);
});
test("result TTL starts at completion and unknown outcomes are not retried", async () => {
  const f = queueFixture();
  let runs = 0;
  const id = f.submit({ action: "click" }, async () => {
    runs++;
    throw new Fault("FAILED", { dispatched: null });
  });
  f.queue.pump();
  await next();
  f.queue.pump();
  assert.equal(f.read(id).state, "unknown");
  assert.equal(runs, 1);
  f.advance(cfg.queue.resultSeconds * 1000);
  assert.throws(() => f.read(id), /TASK_NOT_FOUND/);
});
test("a session-scoped controller loses its credentials when the target lease ends", () => {
  const { s } = setup(),
    sessions = new Map([[s.id, s]]),
    control = new Control(cfg.management, sessions);
  const c = {
    ...A,
    proof: control.issue(A, undefined, "manager", {
      role: "sessions",
      limit: s.id,
    }),
  };
  control.require(c, "sessions", s.id);
  sessions.clear();
  assert(!control.owns(c));
});
test("paused queue can reject explicitly, manual emergency survives inactivity", () => {
  let now = 0;
  const gate = new RunGate(
    { ...cfg, pause: { ...cfg.pause, whilePaused: "reject" } },
    () => now,
  );
  gate.pause();
  assert.throws(() => gate.ensure("s", true), /EXECUTION_PAUSED/);
  gate.halt();
  now += 86400000;
  gate.sweep(new Map());
  assert.throws(() => gate.ensure("s", true), /EMERGENCY_STOPPED/);
  gate.resume();
  gate.ensure("s");
});
test("unknown key release is reported separately from undelivered input", async () => {
  const gate = new RunGate(cfg);
  await assert.rejects(
    gate.run({ action: "hold" }, signal, async () => {
      markSent();
      gate.halt();
      throw new Fault("RELEASE_UNCONFIRMED");
    }),
    /RELEASE_UNCONFIRMED/,
  );
  assert.equal(gate.status().releaseUnconfirmed, 1);
  assert.equal(gate.status().unknown, 1);
});
test("hotkey installation and current foreground coverage are separate", () => {
  const levels = new Map([
    [3, 0x2000],
    [4, 0x3000],
  ]);
  let foreground = 3,
    queries = 0;
  const state = (listener: number, ready = true) =>
    hotkeyCoverage(ready, listener, {
      foregroundPid: () => {
        queries++;
        return foreground;
      },
      processLevel: (pid) => {
        const rid = levels.get(pid);
        return {
          pid,
          rid,
          level: !rid ? "unknown" : rid === 0x3000 ? "high" : "medium",
          ...(!rid ? { reason: "access_denied" } : {}),
        };
      },
    });
  assert.equal(state(3, false).coverage, "inactive");
  assert.equal(queries, 0);
  assert.equal(state(3).ready, true);
  foreground = 4;
  assert.deepEqual(state(3), {
    hookReady: true,
    ready: false,
    coverage: "insufficient",
    listenerLevel: "medium",
    foregroundLevel: "high",
    warning: "HOTKEY_FOREGROUND_HIGHER",
  });
  assert.equal(state(4).ready, true);
  foreground = 5;
  assert.equal(state(3).warning, "HOTKEY_COVERAGE_UNKNOWN");
  assert.equal(state(3).ready, false);
  foreground = 0;
  assert.equal(state(3).coverage, "unknown");
  foreground = 3;
  assert.equal(state(4).ready, true);
  assert.equal(state(3).ready, true);
  assert.equal(
    hotkeyCoverage(true, 3, {
      foregroundPid: () => {
        throw Error("desktop unavailable");
      },
    }).coverage,
    "unknown",
  );
});
