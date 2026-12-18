import test from "node:test";
import assert from "node:assert/strict";
import { PassThrough } from "node:stream";
import { setImmediate as tick } from "node:timers/promises";
import { cfg } from "../src/backend.ts";
import { Hotkey } from "../src/manager/hotkey.ts";
import type { Listener } from "../src/manager/hotkey-listener.ts";
import { HotkeyChannel } from "../src/execution/hotkey-channel.ts";

function fixture(config = {}, delayed = false, unknown = false) {
  const pipe = new PassThrough();
  const host = new HotkeyChannel(pipe);
  const errors: string[] = [];
  let starts = 0,
    stops = 0;
  let lastStop: () => void, release: () => void;
  const local: Listener = async (_, signal, ready, stop) => {
    starts++;
    lastStop = stop;
    ready(11);
    return new Promise((resolve) => {
      release = () => resolve("HOTKEY_EXITED");
      if (!delayed) signal.addEventListener("abort", release, { once: true });
    });
  };
  const key = new Hotkey(
    { ...cfg.emergencyStop, enabled: true, hotkey: "Ctrl+F10", ...config },
    {
      foregroundPid: () => 13,
      processLevel: (pid) =>
        pid === 12 || (unknown && pid === 13)
          ? { pid, level: "unknown", reason: "access_denied" }
          : pid === 13
            ? { pid, level: "high", rid: 0x3000 }
            : { pid, level: "medium", rid: 0x2000 },
    },
    local,
  );
  key.start(
    () => stops++,
    (code) => errors.push(code),
  );
  return {
    key,
    host,
    pipe,
    errors,
    counts: () => [starts, stops],
    trigger: () => lastStop(),
    release: () => release(),
  };
}

test("handover waits for local release, checks host integrity and ignores stale stops", async () => {
  const f = fixture({}, true);
  await tick();
  assert.equal(f.key.status().coverage, "insufficient");
  f.key.follow(f.host);
  await tick();
  assert.equal(f.key.status().switching, true);
  assert.equal(f.pipe.read(), null);
  f.release();
  await tick();
  assert.equal(String(f.pipe.read()), "HOTKEY START 121 2 1\n");
  f.trigger();
  f.host.receive("HOTKEY READY 12 8192");
  f.host.receive("HOTKEY STOP");
  assert.deepEqual(f.counts(), [1, 0]);
  f.host.receive("HOTKEY READY 12 12288");
  assert.equal(f.key.status().listenerLevel, "high");
  assert.equal(f.key.status().ready, true);
  f.key.follow(f.host);
  f.host.receive("HOTKEY STOP");
  assert.deepEqual(f.counts(), [1, 1]);
  assert.equal(f.pipe.read(), null);
  f.host.close(true);
  await tick();
  f.host.receive("HOTKEY STOP");
  assert.equal(f.key.status().source, "local");
  assert.equal(f.key.status().fallback, undefined);
  assert.deepEqual(f.counts(), [2, 1]);
  assert.deepEqual(f.errors, []);
  f.key.close();
  f.release();
});

test("failure drops back to the Manager once, including a disappearing host", async () => {
  for (const result of ["CONFLICT", "UNAVAILABLE", "EXITED", "HOST_EXITED"]) {
    const f = fixture({ consume: false });
    await tick();
    f.key.follow(f.host);
    await tick();
    assert.equal(String(f.pipe.read()), "HOTKEY START 121 2 0\n");
    if (result === "HOST_EXITED") f.host.close(false);
    else f.host.receive("HOTKEY " + result);
    await tick();
    f.key.follow(f.host);
    f.trigger();
    assert.deepEqual(f.counts(), [2, 1]);
    assert.equal(f.key.status().source, "local");
    assert.equal(f.key.status().fallback, "HOTKEY_" + result);
    assert.equal(f.key.status().coverage, "insufficient");
    assert.deepEqual(f.errors, ["HOTKEY_" + result]);
    f.key.close();
  }
});

test("disabled or local-only policies never arm an elevated hook", async () => {
  for (const enabled of [true, false]) {
    const f = fixture({ enabled, followElevation: !enabled });
    await tick();
    f.key.follow(f.host);
    await tick();
    assert.equal(f.pipe.read(), null);
    assert.deepEqual(f.counts(), [Number(enabled), 0]);
    f.key.close();
  }
});

test("an already retiring host cannot arm after a slow local release", async () => {
  const f = fixture({}, true);
  await tick();
  f.key.follow(f.host);
  f.host.retire();
  f.release();
  await tick();
  assert.equal(f.pipe.read(), null);
  assert.equal(f.key.status().source, "local");
  assert.equal(f.key.status().fallback, undefined);
  assert.deepEqual(f.errors, []);
  f.key.close();
  f.release();
});

test("shutdown disarms the host without a late callback or local restart", async () => {
  const f = fixture();
  await tick();
  f.key.follow(f.host);
  await tick();
  f.pipe.read();
  f.key.close();
  assert.equal(String(f.pipe.read()), "HOTKEY OFF\n");
  f.host.receive("HOTKEY READY 12 12288");
  f.host.receive("HOTKEY STOP");
  f.host.close(true);
  await tick();
  assert.equal(f.key.status().hookReady, false);
  assert.deepEqual(f.counts(), [1, 0]);
});

test("host arming timeout waits for disarm and rejects late READY", async (t) => {
  t.mock.timers.enable({ apis: ["setTimeout"] });
  const f = fixture();
  await tick();
  f.key.follow(f.host);
  await tick();
  f.pipe.read();
  t.mock.timers.tick(5001);
  assert.equal(String(f.pipe.read()), "HOTKEY OFF\n");
  f.host.receive("HOTKEY READY 12 12288");
  f.host.receive("HOTKEY STOP");
  assert.equal(f.key.status().ready, false);
  assert.deepEqual(f.counts(), [1, 0]);
  f.host.receive("HOTKEY EXITED");
  await tick();
  assert.deepEqual(f.counts(), [2, 0]);
  assert.equal(f.key.status().fallback, "HOTKEY_TIMEOUT");
  f.key.close();
});

test("host checks only the current foreground, shares requests and drops stale replies", async () => {
  const f = fixture({}, false, true);
  await tick();
  f.key.follow(f.host);
  await tick();
  f.pipe.read();
  f.host.receive("HOTKEY READY 12 12288");
  const a = f.key.snapshot(),
    b = f.key.snapshot();
  assert.equal(String(f.pipe.read()), "HOTKEY CHECK 1\n");
  f.host.receive("HOTKEY LEVEL 1 13 12288");
  assert.equal((await a).coverage, "compatible");
  assert.equal((await b).foregroundLevel, "high");
  const changed = f.key.snapshot();
  assert.equal(String(f.pipe.read()), "HOTKEY CHECK 2\n");
  f.host.receive("HOTKEY LEVEL 1 13 12288");
  f.host.receive("HOTKEY LEVEL 2 15 12288");
  assert.equal((await changed).coverage, "unknown");
  const high = f.key.snapshot();
  f.host.receive("HOTKEY LEVEL 3 13 16384");
  assert.equal((await high).coverage, "insufficient");
  f.host.retire();
  f.host.receive("HOTKEY EXITED");
  await tick();
  assert.equal(f.key.status().source, "local");
  assert.equal(f.key.status().fallback, undefined);
  assert.deepEqual(f.errors, []);
  f.key.close();
});

test("foreground sampling fails closed on timeout or host disconnect", async (t) => {
  t.mock.timers.enable({ apis: ["setTimeout"] });
  const f = fixture({}, false, true);
  await tick();
  f.key.follow(f.host);
  await tick();
  f.host.receive("HOTKEY READY 12 12288");
  const slow = f.key.snapshot();
  t.mock.timers.tick(101);
  assert.equal((await slow).coverage, "unknown");
  const pending = f.key.snapshot();
  f.host.close(false);
  assert.equal((await pending).ready, false);
  await tick();
  f.key.close();
});
