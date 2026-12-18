import { test } from "node:test";
import a from "node:assert/strict";
import { WindowAccess } from "../src/manager/window-access.ts";
import { cfg } from "../src/backend.ts";
import { SnapshotCache } from "../src/snapshot-cache.ts";
import { Desktop, describe } from "../src/desktop.ts";
import { obj, type Obj, type Session } from "../src/core.ts";
import { setup, deferred } from "./fixture.ts";

function fixture() {
  let now = 1000,
    reads = 0,
    clicks = 0;
  const access = new WindowAccess(5, () => now);
  const snapshots = new SnapshotCache(cfg.accessibility);
  const { s, win } = setup();
  let block: Promise<void> | undefined;
  const started = deferred();
  function create(instance: string) {
    const d = new Desktop(
      async (method, args): Promise<Obj> => {
        if (method.endsWith("ListWindows")) return { windows: [win] };
        if (method.endsWith("GetTree")) {
          reads++;
          return {
            window: win.ref,
            snapshotId: "server" + reads,
            nodes: [{ elementId: "1", role: "button", name: "Test" }],
          };
        }
        if (method.endsWith("Screenshot"))
          return {
            format: "IMAGE_FORMAT_JPEG",
            image: "Zg==",
            imageSize: { width: 100, height: 50 },
          };
        clicks++;
        started.resolve();
        await block;
        return { report: { delivery: (args.target as Obj).delivery } };
      },
      {
        bind: (w) => ({
          identity: "verified",
          read: () => w,
          verify: () => true,
          change: async () => ({}),
        }),
      },
      cfg,
      { instance, access, snapshots, pid: 42 },
    );
    return d;
  }
  const d = create("normal");
  const session = (id: string, owner: string, desktop = d): Session => ({
    ...s,
    id,
    owner,
    context: id,
    executor: desktop.instance,
    target: desktop.bind([describe(win)], { pid: win.app.pid }),
  });
  const A = session("a", "one"),
    A2 = session("a2", "one"),
    B = session("b", "two");
  const run = (s: Session, q: Obj, desktop = d) =>
    desktop.execute(s, q, Date.now() + 4000);
  return {
    A,
    A2,
    B,
    d,
    create,
    session,
    access,
    run,
    win,
    started,
    delay: (p: Promise<void>) => {
      block = p;
    },
    advance: (n: number) => (now += n),
    stats: () => ({ reads, clicks }),
  };
}
const click = { action: "click", x: 10, y: 10 };
test("owner chain blocks every button variant, no implicit GetTree, cached reads and shots stay usable", async () => {
  const { A, A2, B, d, run, advance, stats } = fixture();
  const old = obj(await run(B, { action: "tree" }));
  await run(A, click);
  await run(A2, { action: "tree", refresh: true });
  await run(A2, click);
  a.equal(
    (await d.probeBound(B.target!, Date.now() + 2000, "auto", {}, B.owner))
      ?.source,
    "skipped",
  );
  await a.rejects(
    async () =>
      d.probeBound(B.target!, Date.now() + 2000, "manual", {}, B.owner),
    /TARGET_BUSY/,
  );
  await a.rejects(run(B, { action: "info", forceProbe: true }), /TARGET_BUSY/);
  for (const action of ["click", "double", "right", "middle", "drag"]) {
    await a.rejects(
      run(B, { ...click, action, foreground: true }),
      /TARGET_BUSY/,
    );
  }
  await a.rejects(
    run(B, {
      action: "run",
      steps: ["down", "up"].map((action) => ({
        ...click,
        action,
        foreground: true,
      })),
    }),
    /TARGET_BUSY/,
  );
  await a.rejects(
    run(B, { action: "click", snapshotId: old.snapshotId, id: "1" }),
    /TARGET_BUSY/,
  );
  await a.rejects(
    run(B, { action: "run", steps: [{ action: "key", key: "A" }, click] }),
    /TARGET_BUSY/,
  );
  await a.rejects(run(B, { action: "find", name: "Test" }), /TARGET_BUSY/);
  await a.rejects(run(B, { action: "tree", refresh: true }), /TARGET_BUSY/);
  a.equal(
    obj(await run(B, { action: "tree", snapshotId: old.snapshotId }))
      .snapshotId,
    old.snapshotId,
  );
  advance(4999);
  await run(B, { action: "shot" });
  a.ok(B.frame);
  await a.rejects(run(B, click), /TARGET_BUSY/);
  a.deepEqual(stats(), { reads: 2, clicks: 2 });
  advance(1);
  await run(B, click);
  a.equal(stats().clicks, 3);
});
test("standalone screenshot proceeds while the writer is in flight but another batch cannot interleave", async () => {
  const { A, B, run, delay, started } = fixture();
  const cached = obj(await run(B, { action: "tree" }));
  const gate = deferred();
  delay(gate.promise);
  const pending = run(A, { action: "run", steps: [click] });
  await started.promise;
  try {
    a.ok(obj(await run(B, { action: "shot" })).frame);
    a.ok(B.frame);
    a.equal(
      obj(await run(B, { action: "tree", snapshotId: cached.snapshotId }))
        .snapshotId,
      cached.snapshotId,
    );
    await a.rejects(
      run(B, { action: "run", steps: [{ action: "shot" }] }),
      /TARGET_BUSY/,
    );
  } finally {
    gate.resolve();
    await pending;
  }
  a.equal(
    B.frame,
    undefined,
    "coordinates from an overlapping shot cannot be reused",
  );
});
test("last matching owner release removes the chain, shots never take ownership", async () => {
  const { A, A2, B, access, run } = fixture();
  await run(A, click);
  access.sweep(
    new Map([
      [A2.id, A2],
      [B.id, B],
    ]),
  );
  await a.rejects(run(B, click), /TARGET_BUSY/);
  access.sweep(new Map([[B.id, B]]));
  await run(B, click);
});
test("verified equivalent windows share locks across executors, never snapshots or frames", async () => {
  const { A, run, d, create, session } = fixture();
  const other = create("second");
  const b = session("b", "other", other);
  const tree = obj(await run(b, { action: "tree" }, other));
  await run(b, { action: "shot" }, other);
  a.ok(b.frame);
  const skip = await d.probeBound(
    A.target!,
    Date.now() + 500,
    "skip",
    {},
    A.owner,
  );
  a.equal(skip?.source, "skipped");
  await run(A, click);
  a.equal(b.frame, undefined);
  await a.rejects(run(b, click, other), /TARGET_BUSY/);
  a.throws(
    () =>
      other.ax!.actionRequest(b, b.target!, {
        action: "click",
        id: "1",
        snapshotId: tree.snapshotId,
      }),
    /STALE_SNAPSHOT/,
  );
  await a.rejects(run(b, { action: "shot" }, d), /STALE_EXECUTOR/);
  d.close();
  other.close();
});
