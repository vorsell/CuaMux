import { test } from "node:test";
import a from "node:assert/strict";
import { cfg } from "../src/backend.ts";
import { SnapshotCache } from "../src/snapshot-cache.ts";
import { indexTree } from "../src/tree.ts";
import { Desktop } from "../src/desktop.ts";
import { setup } from "./fixture.ts";
import { obj, type Obj } from "../src/core.ts";
function fixture(max = 5) {
  const { s } = setup(),
    other = { ...s, id: "second" };
  const cache = new SnapshotCache({
    cacheSeconds: 300,
    cacheMiB: 1,
    maxSnapshots: max,
  });
  const save = (bytes = 123, session = s) =>
    cache.save(session, session.target!, {
      bytes,
      geometry: "",
      tree: indexTree({
        snapshotId: "repeated",
        nodes: [],
        sourceTruncated: false,
      }),
    });
  return { cache, s, other, save };
}
test("global IDs never repeat, historical LRU touch cannot change current or session ownership", () => {
  const { cache, s, other, save } = fixture();
  const [one, two, three, four, five] = Array.from({ length: 5 }, () => save());
  cache.touch(one);
  const six = save();
  a.equal(cache.latest(s), six);
  a.equal(cache.require(s, one.tree.snapshotId), one);
  a.throws(() => cache.require(s, two.tree.snapshotId), /STALE_SNAPSHOT/);
  a.throws(() => cache.require(other, one.tree.snapshotId), /STALE_SNAPSHOT/);
  a.equal(
    new Set([one, two, three, four, five, six].map((e) => e.tree.snapshotId))
      .size,
    6,
  );
  a.equal(five.actionable, false);
  cache.manage(s, { drop: six.tree.snapshotId });
  a.equal(cache.latest(s), undefined);
  a.equal(cache.manage(s, {}).snapshots.length, 4);
  a.ok(!cache.manage(s, {}).snapshots.some((x) => x.actionable));
  cache.manage(s, { clear: true });
  a.equal(cache.manage(s, {}).globalBytes, 0);
});
test("cache admission is atomic and protects other current entries and active diff baselines", async () => {
  const { cache, s, other, save } = fixture();
  const h = save(200000),
    current = save(300000),
    foreign = save(400000, other);
  await cache.using(h, async () => {
    a.throws(() => save(700000), /SNAPSHOT_CACHE_FULL/);
    a.equal(cache.latest(s), current);
    a.equal(cache.latest(other), foreign);
    a.equal(cache.manage(s, {}).globalBytes, 900000);
  });
  const fresh = save(300000);
  a.throws(() => cache.require(s, h.tree.snapshotId), /STALE_SNAPSHOT/);
  a.equal(cache.latest(other), foreign);
  a.equal(cache.latest(s), fresh);
  const final = save(600000);
  a.equal(cache.latest(s), final);
  a.equal(cache.manage(s, {}).snapshots.length, 1);
});
test("global LRU respects access across sessions while listing and sweeping do not extend idle TTL", (ctx) => {
  ctx.mock.timers.enable({ apis: ["Date"], now: 1000 });
  const { cache, s, other, save } = fixture();
  const a1 = save(150000);
  save(150000);
  const b1 = save(150000, other);
  save(150000, other);
  ctx.mock.timers.tick(1000);
  cache.touch(a1);
  save(500000);
  a.throws(() => cache.require(other, b1.tree.snapshotId), /STALE_SNAPSHOT/);
  a.equal(cache.require(s, a1.tree.snapshotId), a1);
  ctx.mock.timers.tick(298000);
  cache.manage(s, {});
  cache.sweep();
  ctx.mock.timers.tick(1000);
  a.equal(cache.manage(s, {}).snapshots.length, 2);
  a.equal(cache.manage(other, {}).snapshots.length, 0);
  ctx.mock.timers.tick(1000);
  a.equal(cache.manage(s, {}).globalBytes, 0);
});
test("input leaves a read-only baseline. Paged comparisons use only the original pair", async () => {
  const { win, s } = setup();
  let lists = 0,
    trees = 0,
    acts = 0;
  const d = new Desktop(
    async (method, args): Promise<Obj> => {
      if (method.endsWith("ListWindows")) {
        lists++;
        return { windows: [win] };
      }
      if (method.endsWith("GetTree")) {
        trees++;
        return {
          window: args.window,
          snapshotId: "reused",
          truncated: false,
          nodes: [0, 1, 2].map((i) => ({
            elementId: String(i),
            role: "button",
            name: "b" + i,
            value: String(trees),
          })),
        };
      }
      acts++;
      a.equal(obj(args.element).snapshotId, "reused");
      return { report: { delivery: args.delivery } };
    },
    undefined,
    cfg,
  );
  const run = async (action: string, opts: Obj = {}) =>
    obj(await d.execute(s, { action, ...opts }, Date.now() + 5000));
  await a.rejects(run("diff"), /DIFF_BASELINE_MISSING/);
  const base = (await run("tree")).snapshotId;
  await run("click", { snapshotId: base, id: 0 });
  await a.rejects(run("click", { snapshotId: base, id: 0 }), /STALE_SNAPSHOT/);
  const first = await run("diff", { count: 1 });
  a.equal(first.fromSnapshotId, base);
  a.notEqual(first.snapshotId, base);
  a.equal(first.nextOffset, 1);
  a.equal(obj(first.summary).changed, 3);
  const count = lists;
  const next = await run("diff", {
    from: base,
    snapshotId: first.snapshotId,
    offset: 1,
  });
  a.equal((next.changes as Obj[]).length, 2);
  a.equal(lists, count);
  a.equal(trees, 2);
  await a.rejects(run("diff", { offset: 1 }), /DIFF_PAIR_REQUIRED/);
  a.equal((await run("find", { snapshotId: base, name: "b" })).matches, 3);
  await a.rejects(run("click", { snapshotId: base, id: 0 }), /STALE_SNAPSHOT/);
  a.equal(acts, 1);
  await run("snapshot", { drop: first.snapshotId });
  await a.rejects(run("diff"), /DIFF_BASELINE_MISSING/);
  a.equal((await run("tree", { snapshotId: base })).snapshotId, base);
  win.ref.epoch = "900";
  await a.rejects(run("info"), /TARGET_GONE/);
  a.equal((await run("snapshot")).globalBytes, 0);
});
