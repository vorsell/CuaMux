import a from "node:assert/strict";
import { test } from "node:test";
import { cfg } from "../src/backend.ts";
import { Accessibility } from "../src/accessibility.ts";
import { probeMode } from "../src/probe-manager.ts";
import { Fault, type Obj } from "../src/core.ts";
import { Desktop, describe } from "../src/desktop.ts";
import { setup } from "./fixture.ts";
const end = () => Date.now() + 3000;
function fixture(enabled = true) {
  const { s, win } = setup(),
    t = s.target!;
  const stats = { calls: 0, fail: false, empty: false };
  const ax = new Accessibility(
    { ...cfg.accessibility, probeOnAcquire: enabled },
    async (_method, args) => {
      stats.calls++;
      if (stats.fail) throw new Fault("RPC_TIMEOUT");
      return {
        window: args.window,
        snapshotId: "hidden",
        nodes: stats.empty
          ? []
          : [{ elementId: "0", name: "sensitive", role: "button" }],
      };
    },
  );
  const view = { win: describe(win), current: async () => describe(win) };
  const capture = () =>
    ax.read(s, t, "app", { action: "tree", refresh: true }, end(), view);
  const current = () =>
    ax.local(s, { action: "snapshot" }) as { snapshots: Obj[] };
  return { ax, s, t, stats, capture, current };
}
test("explicit switches and legacy info work, misuse fails before dispatch", async () => {
  a.equal(probeMode({ action: "info", probeTree: true }), "manual");
  a.equal(probeMode({ action: "info", forceProbe: true }), "manual");
  a.equal(probeMode({ action: "target", noProbe: true }), "skip");
  a.throws(
    () => probeMode({ action: "acquire", forceProbe: true }),
    /PROBE_TARGET_REQUIRED/,
  );
  a.throws(
    () =>
      probeMode({
        action: "acquire",
        target: "app",
        forceProbe: true,
        noProbe: true,
      }),
    /PROBE_CONFLICT/,
  );
  const { run, stats } = setup();
  for (const bad of [
    { action: "tree", forceProbe: true },
    { action: "info", forceProbe: "true" },
    { action: "info", noProbe: true },
  ]) {
    await a.rejects(
      run({ action: "run", steps: [{ action: "info" }, bad] }),
      /BAD_PROBE/,
    );
  }
  a.equal(stats.lists, 0);
});
test("noProbe returns existing summaries, force overrides disabled default and backend remains authoritative", async () => {
  const { ax, t, stats, current } = fixture(false);
  for (const mode of ["auto", "skip", "info"] as const)
    a.equal((await ax.probe(t, "app", end(), mode)).source, "skipped");
  a.equal(stats.calls, 0);
  const forced = await ax.probe(t, "app", end(), "manual");
  a.equal(forced.source, "probe");
  a.equal(forced.cached, false);
  a.equal((await ax.probe(t, "app", end(), "skip")).source, "cache");
  a.equal(current().snapshots.length, 0);
  ax.backendSupported = false;
  a.equal((await ax.probe(t, "app", end(), "manual")).source, "backend");
  a.equal(stats.calls, 1);
});
test("same-window snapshot fills a missing summary without touching LRU, exposing data or revoking control", async (ctx) => {
  ctx.mock.timers.enable({ apis: ["Date"], now: 1700000000000 });
  const { ax, t, stats, capture, current } = fixture();
  stats.empty = true;
  await capture();
  const before = current().snapshots[0].lastUsed;
  ctx.mock.timers.tick(31000);
  const hit = await ax.probe({ ...t }, "app", end(), "auto");
  a.equal(hit.source, "snapshot");
  a.equal(hit.status, "empty");
  a.equal(hit.cached, true);
  a.equal(current().snapshots[0].lastUsed, before);
  a.equal(current().snapshots[0].actionable, true);
  a.equal(stats.calls, 1);
  const miss = await ax.probe({ ...t, epoch: "new" }, "other", end(), "skip");
  a.equal(miss.source, "skipped");
});
test("auto checks again under the lock, manual failures report actual invalidations", async () => {
  const { ax, t, stats, capture, s, current } = fixture();
  const hit = await ax.probe(t, "class2", end(), "auto", async (read) => {
    await capture();
    return read();
  });
  a.equal(hit.source, "snapshot");
  a.equal(hit.invalidatedActionableSnapshots, 0);
  a.equal(stats.calls, 1);
  a.doesNotMatch(JSON.stringify(hit), /hidden|sensitive|snapshotId/);
  const e = current().snapshots[0];
  const q = { action: "click", snapshotId: e.snapshotId, id: "0" };
  a.ok(ax.actionRequest(s, t, q));
  stats.fail = true;
  const force = await ax.probe(t, "app", end(), "manual");
  a.equal(force.status, "timeout");
  a.equal(force.source, "probe");
  a.equal(force.invalidatedActionableSnapshots, 1);
  a.equal(current().snapshots.length, 1);
  a.throws(() => ax.actionRequest(s, t, q), /STALE_SNAPSHOT/);
  a.equal(
    (await ax.probe(t, "app", end(), "info")).invalidatedActionableSnapshots,
    0,
  );
  a.equal(
    (await ax.probe(t, "app", end(), "manual")).invalidatedActionableSnapshots,
    0,
  );
});
test("concurrent automatic binding joins a formal capture even when application keys differ", async () => {
  const { ax, t, capture, stats, current } = fixture();
  const pending = capture();
  const joined = ax.probe({ ...t }, "another-key", end(), "auto");
  await pending;
  const report = await joined;
  a.equal(report.source, "shared");
  a.equal(report.status, "available");
  a.equal(report.invalidatedActionableSnapshots, 0);
  a.doesNotMatch(JSON.stringify(report), /hidden|sensitive|snapshotId/);
  a.equal(stats.calls, 1);
  a.equal(current().snapshots[0].actionable, true);
});
test("automatic or forced binding never steals a busy window lock", async () => {
  const { s } = setup(),
    t = s.target!;
  let reads = 0;
  const d = new Desktop(
    async (_m, args) => {
      reads++;
      return { window: args.window, snapshotId: "one", nodes: [] };
    },
    undefined,
    cfg,
  );
  await d.locks.run(["window:" + t.id], async () => {
    for (const mode of ["auto", "manual"] as const) {
      const report = await d.probeBound(t, end(), mode);
      a.equal(report?.source, "skipped");
      a.equal(report?.invalidatedActionableSnapshots, 0);
    }
  });
  a.equal(reads, 0);
  a.equal((await d.probeBound(t, end()))?.source, "probe");
  a.equal(reads, 1);
});
