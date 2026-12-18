import test from "node:test";
import assert from "node:assert/strict";
import { PassThrough } from "node:stream";
import { ElevatedBackend } from "../src/execution/elevated.ts";
import { HotkeyChannel } from "../src/execution/hotkey-channel.ts";
import { Backend, cfg } from "../src/backend.ts";
import { Registry, Fault, secret } from "../src/core.ts";
import { Elevation } from "../src/execution/elevation.ts";
import { ExecutionRouter } from "../src/execution/router.ts";
import { Requests } from "../src/manager/requests.ts";
import { Results } from "../src/results.ts";
import type { NativeWindows } from "../src/wait.ts";
import { setup, defaults, deferred } from "./fixture.ts";

const caller = {
  owner: defaults.owner,
  context: defaults.context,
  actor: secret(),
  peer: 1,
};
async function fixture(identity = "one", start = async () => {}) {
  const sessions = new Registry(60000),
    requests = new Requests(cfg.requests);
  const results = new Results(cfg.results, cfg.accessibility);
  const { win } = setup();
  const native: NativeWindows = {
    bind: (w) => ({
      identity: w.id === "other" ? identity : "one",
      verify: () => true,
      read: () => w,
      change: async () => ({}),
    }),
  };
  const log = () => {};
  function create(elevated: boolean) {
    return (exit: () => void) => {
      const b = elevated ? new ElevatedBackend(exit) : new Backend(exit);
      if (b instanceof ElevatedBackend)
        b.hotkey = new HotkeyChannel(new PassThrough());
      b.start = async () => {
        if (elevated) {
          await start();
          b.level = { pid: 123, level: "high", rid: 12288 };
        }
      };
      b.rpc = async () => ({
        windows: [
          { ...win, ref: elevated ? { id: "other", epoch: "3" } : win.ref },
        ],
      });
      return b;
    };
  }
  const normal = new ExecutionRouter(
    sessions.items,
    native,
    create(false),
    log,
  );
  const high = new ExecutionRouter(
    sessions.items,
    native,
    create(true),
    log,
    normal,
  );
  const env = new Elevation(normal, sessions, requests, results, native, high);
  const end = Date.now() + 10000;
  const plain = await normal.wake(end);
  const original = plain.desktop.bind(await plain.desktop.windows(end), {
    pid: 12,
  });
  const lease = sessions.acquire({ ...defaults, target: original });
  const s = sessions.items.get(lease.session)!;
  s.executor = plain.id;
  const t = requests.create(caller, "elevation", { maxOperations: 3 }, s, true);
  const activate = () =>
    requests.activate(t, (check) => env.activate(t, check));
  return {
    env,
    normal,
    high,
    s,
    requests,
    original,
    t,
    activate,
    results,
    sessions,
  };
}
test("publish the hotkey channel only after startup or session authorization succeeds", async () => {
  for (const single of [false, true]) {
    const f = await fixture();
    const approved: unknown[] = [];
    f.env.onHotkeyHost = (host) => {
      approved.push(host);
    };
    if (single) {
      f.normal.retire("TEST");
      f.sessions.items.clear();
      await f.env.start(caller, new AbortController().signal);
    } else await f.activate();
    assert.equal(approved.length, 1);
    assert.equal(approved[0], (f.high.live!.backend as ElevatedBackend).hotkey);
    f.env.close();
    f.normal.close();
  }
});
test("map by native identity across distinct TC ids and restore the ordinary binding on helper failure", async () => {
  const f = await fixture();
  await f.activate();
  assert.equal(f.s.target?.id, "other");
  assert.equal(f.s.executor, f.high.live?.id);
  assert.equal(f.normal.access, f.high.access);
  assert.equal(f.normal.snapshots, f.high.snapshots);
  assert.throws(
    () => f.env.get(f.s, { ...caller, actor: secret() }),
    /ELEVATED_CLIENT_DENIED/,
  );
  const scope = f.env.resultScope(caller),
    page = f.results.save(scope, "info", "tokenless data", true)!;
  assert("resultId" in page);
  f.high.live!.backend.exit();
  f.env.sweep();
  assert.equal(f.s.target, f.original);
  assert.equal(f.t.state, "revoked");
  assert.equal(f.s.executor, f.normal.live?.id);
  await assert.rejects(
    f.results.request(scope, { id: page.resultId }, Date.now() + 500),
    /RESULT_NOT_FOUND/,
  );
  f.env.close();
  f.normal.close();
});
test("wrong native mapping and UAC denial leave normal target and lease untouched", async () => {
  for (const f of [
    await fixture("wrong"),
    await fixture("one", async () => {
      throw new Fault("UAC_CANCELLED");
    }),
  ]) {
    let armed = false;
    f.env.onHotkeyHost = () => {
      armed = true;
    };
    await assert.rejects(
      f.activate(),
      /WINDOW_MAPPING_AMBIGUOUS|UAC_CANCELLED/,
    );
    assert.equal(f.s.target, f.original);
    assert.equal(f.t.state, "failed");
    assert.equal(armed, false);
    assert(!f.high.live);
    assert.equal(f.env.status().grants, 0);
    f.env.close();
    f.normal.close();
  }
});
test("no operation lock across approval, revoke during startup cannot publish a late grant", async () => {
  const gate = deferred(),
    entered = deferred();
  const f = await fixture("one", async () => {
    entered.resolve();
    await gate.promise;
  });
  let armed = false;
  f.env.onHotkeyHost = () => {
    armed = true;
  };
  const pending = f.activate();
  await entered.promise;
  assert.equal(f.normal.access.locks.held.size, 0);
  assert(![...f.s.leases.values()].some((l) => l.busy));
  f.env.revokeAll(false);
  gate.resolve();
  await assert.rejects(pending, /REQUEST_CLOSED/);
  assert.equal(f.t.state, "cancelled");
  assert.equal(armed, false);
  assert.equal(f.s.target, f.original);
  assert.equal(f.high.live, undefined);
  f.env.close();
  f.normal.close();
});
test("revocation interrupts a wait, clears frames and prevents the following step", async () => {
  const f = await fixture();
  await f.activate();
  const grant = f.env.get(f.s, caller)!;
  const started = f.env.execute(
    f.s,
    caller,
    {
      action: "run",
      steps: [{ action: "wait", ms: 3000 }, { action: "info" }],
    },
    Date.now() + 5000,
    new AbortController().signal,
  );
  f.env.revoke(f.s);
  await assert.rejects(started, /CLIENT_DISCONNECTED|ELEVATION_REVOKED/);
  assert.equal(grant.budget.used, 0);
  assert(f.high.live);
  assert.equal(f.s.target, f.original);
  f.env.revokeAll(true);
  assert(!f.high.live);
  f.env.close();
  f.normal.close();
});
test("management-only result pages do not travel with an owner name or a replacement delegation", async () => {
  const results = new Results(cfg.results, cfg.accessibility);
  const scope = { ...defaults, delegation: secret() };
  const saved = results.save(scope, "sessions", "sensitive", true)!;
  assert("resultId" in saved);
  const page = { id: saved.resultId };
  await assert.rejects(
    results.request(defaults, page, Date.now() + 500),
    /RESULT_NOT_FOUND/,
  );
  await assert.rejects(
    results.request({ ...scope, delegation: secret() }, page, Date.now() + 500),
    /RESULT_NOT_FOUND/,
  );
  assert.equal(
    ((await results.request(scope, page, Date.now() + 500)) as { text: string })
      .text,
    "sensitive",
  );
});
