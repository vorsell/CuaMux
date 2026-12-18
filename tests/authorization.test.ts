import { PassThrough } from "node:stream";
import { createHash } from "node:crypto";
import { WindowChannel } from "../src/execution/window-channel.ts";
import { hostHash, hostSources, pinned } from "../src/execution/elevated.ts";
import test from "node:test";
import assert from "node:assert/strict";
import { Registry, Fault, secret, type Obj } from "../src/core.ts";
import {
  Control,
  validatePolicy,
  type Caller,
} from "../src/manager/control.ts";
import { Requests, describeTicket } from "../src/manager/requests.ts";
import { Budget, checkedRpc, cleanup } from "../src/execution/budget.ts";
import { cfg } from "../src/backend.ts";
import { methods } from "../src/tc/compatibility.ts";
import { deferred, setup, defaults } from "./fixture.ts";

function party(): Caller {
  return {
    owner: defaults.owner,
    context: "default",
    actor: secret(),
    peer: 42,
  };
}
const A = party(),
  B = party();
test("independent control proof, non-invasive polling, in-flight exclusion and atomic takeover", () => {
  let now = 100;
  const control = new Control(
    { ...cfg.management, takeoverIdleSeconds: 5 },
    new Map(),
    () => now,
  );
  const a = { ...A, proof: control.issue(A) };
  assert(!control.owns(A));
  assert(!control.owns({ ...B, proof: a.proof }));
  assert.throws(() => control.issue(B), /CONTROL_BUSY/);
  now += 4000;
  control.track(a, { action: "status" })(true);
  control.track(a, { action: "click" })(false);
  const finish = control.track(a, { action: "run" });
  now += 2000;
  assert.throws(() => control.issue(B), /CONTROL_BUSY/);
  finish(true);
  assert.equal(control.status(B).remainingSeconds, 5);
  now += 6000;
  assert(control.owns(a));
  assert(control.status(B).canAcquire);
  const b = { ...B, proof: control.issue(B) };
  assert(!control.owns(a));
  assert(control.owns(b));
  assert.throws(() => control.issue(A), /CONTROL_BUSY/);
  assert(!new Control(cfg.management, new Map()).owns(b));
});
test("manual expiration, session-bound control, disabled and invalid policy", () => {
  const r = new Registry(10000);
  const s = r.acquire(defaults);
  let now = 0;
  const c = new Control(
    {
      ...cfg.management,
      lifetime: "timed",
      renewal: "manual",
      durationSeconds: 5,
    },
    r.items,
    () => now,
  );
  const a = { ...A, proof: c.issue(A) };
  now = 4000;
  c.track(a, { action: "info" })(true);
  now = 5000;
  assert(!c.owns(a));
  a.proof = c.issue(A, s.session, "session");
  assert(c.owns(a));
  r.items.clear();
  assert(!c.owns(a));
  assert.throws(
    () => new Control({ ...cfg.management, enabled: false }, r.items).issue(A),
    /CONTROL_DISABLED/,
  );
  assert.throws(() => c.issue({ ...A, peer: undefined }), /CALLER_UNVERIFIED/);
  assert.throws(
    () =>
      validatePolicy({
        ...cfg,
        elevation: {
          ...cfg.elevation,
          elevateOnStartup: true,
          allowAtStartup: false,
        },
      }),
    /BAD_ELEVATION_POLICY/,
  );
});
test("request deduplication, scoped views, expired/replaced target, no fallback from dialog", async () => {
  let now = 0;
  const { s } = setup();
  const r = new Requests(cfg.requests, undefined, () => now);
  const t = r.create(A, "elevation", {}, s, true);
  assert.equal(t, r.create(A, "elevation", {}, s, true));
  assert.equal(t.mode, "twoStep");
  assert(!JSON.stringify(describeTicket(t)).includes(A.actor));
  assert.throws(() => r.get(B, t.id), /REQUEST_NOT_FOUND/);
  assert.throws(
    () => r.create(A, "elevation", { abilities: ["read", "input"] }, s),
    /REQUEST_PENDING/,
  );
  s.target = { ...s.target! };
  await assert.rejects(
    r.activate(t, async () => {}),
    /TARGET_CHANGED/,
  );
  const expired = r.create(A, "control", {});
  now = expired.expires;
  await assert.rejects(
    r.activate(expired, async () => {}),
    /REQUEST_EXPIRED/,
  );
  const dialog = new Requests({ ...cfg.requests, confirmation: "dialog" });
  await assert.rejects(
    dialog.activate(dialog.create(A, "control", {}), async () => {}),
    /DIALOG_UNAVAILABLE/,
  );
});
test("cancellation during UAC, failed activation, denied, repeated and revoked approvals", async () => {
  const r = new Requests(cfg.requests);
  const t = r.create(A, "control", {}),
    d = deferred();
  const pending = r.activate(t, async (check) => {
    await d.promise;
    check();
  });
  r.cancel(t);
  d.resolve();
  await assert.rejects(pending, /REQUEST_CLOSED/);
  assert.equal(t.state, "cancelled");
  const denied = r.create(A, "control", {});
  r.cancel(denied, true);
  assert.equal(denied.state, "denied");
  const failed = r.create(A, "control", {});
  await assert.rejects(
    r.activate(failed, async () => {
      throw new Fault("UAC_CANCELLED");
    }),
    /UAC_CANCELLED/,
  );
  assert.equal(failed.state, "failed");
  assert.equal(failed.code, "UAC_CANCELLED");
  const active = r.create(A, "control", {});
  await r.activate(active, async () => {});
  await assert.rejects(
    r.activate(active, async () => {}),
    /REQUEST_CLOSED/,
  );
  r.revoke(active);
  assert.equal(active.state, "revoked");
});
test("logical quota rejects a whole batch and excludes skipped steps, caches and failed preflight", async () => {
  const { s, d, calls } = setup();
  const b = new Budget(["read"], () => {}, 1);
  const run = (q: Obj) => d.execute(s, q, Date.now() + 5000, undefined, b);
  await assert.rejects(
    run({ action: "run", steps: [{ action: "shot" }, { action: "shot" }] }),
    /OPERATION_LIMIT/,
  );
  await assert.rejects(run({ action: "click", x: 2, y: 2 }), /ABILITY_DENIED/);
  await assert.rejects(run({ action: "shot", region: [1, 2, -1, -1] }));
  assert.equal(b.used, 0);
  assert.equal(calls.length, 0);
  await run({
    action: "run",
    steps: [{ action: "shot", when: { title: "other" } }],
  });
  assert.equal(b.used, 0);
  await run({ action: "shot" });
  assert.equal(b.used, 1);
  b.preflight([{ a: "tree", q: { snapshotId: "cached" } }], () => false);
  await assert.rejects(run({ action: "shot" }), /OPERATION_LIMIT/);
});
test("RPC refusal is free, unknown delivery is billed once, revoke blocks retries but not input cleanup", async () => {
  const b = new Budget(["read", "input"], () => {}, 2);
  let sent = 0;
  const rpc = checkedRpc(async (_, args) => {
    if (args.local) throw new Fault("UNSUPPORTED", { rpcDispatched: false });
    sent++;
    if (args.fail) throw new Fault("TIMEOUT");
    return {};
  });
  const run = b.operation("click");
  await run(() => rpc(methods.list, {}, 2));
  await assert.rejects(run(() => rpc(methods.pointer, { local: true }, 2)));
  assert.equal(b.used, 0);
  await assert.rejects(run(() => rpc(methods.pointer, { fail: true }, 2)));
  assert.equal(b.used, 1);
  await run(async () => {
    b.cancel.abort();
    await assert.rejects(rpc(methods.pointer, {}, 2), /ELEVATION_REVOKED/);
    await cleanup(() => rpc(methods.pointer, {}, 2));
  });
  // Three wire calls: the internal window check, one input, one release.
  assert.equal(sent, 3);
  assert.equal(b.used, 1);
});
test("pinned Windows helper source and TC version agree", () => {
  const host = hostSources().join("\0");
  assert.equal(createHash("sha256").update(host).digest("hex"), hostHash);
  assert(host.includes(pinned));
  assert.equal(pinned, cfg.sha256);
});
test("window protocol has fixed verbs, charges one operation and never retries an unknown result", async () => {
  const pipe = new PassThrough(),
    ch = new WindowChannel(pipe);
  const id = JSON.stringify(["123", 456, "789", 888, "Window"]);
  const b = new Budget(["read", "window"], () => {}, 2);
  const call = (a: string) =>
    b.operation(a)(() => ch.submit(id, a, 0, 0, Date.now() + 1000));
  await assert.rejects(call("launch"), /UNSUPPORTED/);
  await assert.rejects(
    ch.submit('[123,456,"bad",888,"Window"]', "close", 0, 0, Date.now() + 1000),
    /WINDOW_IDENTITY_UNKNOWN/,
  );
  const first = call("minimize");
  assert.match(String(pipe.read()), /^WINDOW 1 minimize 123 456 789 888 /);
  ch.receive("WINDOW 1 SENT");
  await first;
  assert.equal(b.used, 1);
  const second = call("restore");
  ch.close();
  await assert.rejects(second, /WINDOW_OUTCOME_UNKNOWN/);
  assert.equal(b.used, 2);
  assert.equal(String(pipe.read()).trim().split("\n").length, 1);
});
