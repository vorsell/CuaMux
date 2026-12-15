import a from "node:assert/strict";
import { test } from "node:test";
import { cfg } from "../src/backend.ts";
import { Desktop } from "../src/desktop.ts";
import { Fault, type Obj, type Rect } from "../src/core.ts";
import { setup } from "./fixture.ts";

function fixture() {
  const { s, win } = setup();
  const calls: string[] = [];
  let moved = false;
  const d = new Desktop(
    async (method, args) => {
      calls.push(method);
      if (method.endsWith("/ListWindows")) return { windows: [win] };
      if (method.endsWith("/Screenshot"))
        return {
          image: "ZmFrZQ==",
          format: "IMAGE_FORMAT_JPEG",
          imageSize: { width: 100, height: 50 },
        };
      if (method.endsWith("/GetTree")) {
        if (moved) win.bounds.x++;
        return {
          snapshotId: "s",
          window: args.window,
          nodes: [
            {
              elementId: "0",
              role: "button",
              name: "A",
              bounds: { x: -59, y: 63, width: 25, height: 9 },
            },
            {
              elementId: "1",
              bounds: { x: -70, y: 50, width: 45, height: 30 },
            },
            {
              elementId: "2",
              bounds: { x: 300, y: 180, width: 20, height: 20 },
            },
            { elementId: "3", bounds: { width: 10, height: 25 } },
            { elementId: "4", bounds: { x: -59, width: 0, height: 10 } },
            { elementId: "5" },
          ],
        };
      }
      throw Error("unexpected call " + method);
    },
    undefined,
    cfg,
  );
  const run = (q: Obj) =>
    d.execute(s, q, Date.now() + 5000) as Promise<{
      snapshotId: string;
      nodes: { bounds: Rect | null }[];
      space: string;
      frameId: string;
      element: { bounds: Rect | null };
    }>;
  const shot = async () => {
    await run({ action: "shot", region: [40, 30, 200, 100] });
    return s.frame!.id;
  };
  return {
    s,
    win,
    run,
    shot,
    calls,
    move: () => {
      moved = true;
    },
  };
}
test("bounds are opt-in for trees, searchable in window space, and default to global on details", async () => {
  const { run, calls } = fixture();
  const plain = await run({ action: "tree" });
  a.ok(!("bounds" in plain.nodes[0]));
  const raw = await run({ action: "tree", bounds: true });
  a.equal(raw.space, "screen");
  a.deepEqual(raw.nodes[0].bounds, { x: -59, y: 63, width: 25, height: 9 });
  a.deepEqual(raw.nodes[3].bounds, { x: 0, y: 0, width: 10, height: 25 });
  a.equal(raw.nodes[4].bounds, null);
  a.equal(raw.nodes[5].bounds, null);
  const local = await run({
    action: "find",
    snapshotId: plain.snapshotId,
    space: "window",
    name: "A",
  });
  a.deepEqual(local.nodes[0].bounds, { x: 41, y: 33, width: 25, height: 9 });
  const detail = await run({ action: "element", id: 0 });
  a.deepEqual(detail.element.bounds, raw.nodes[0].bounds);
  a.equal(calls.filter((x) => x.endsWith("/GetTree")).length, 1);
});
test("scale and clip against the real cropped frame, rounding both edges outward", async () => {
  const { shot, run } = fixture();
  const frame = await shot();
  const page = await run({ action: "tree", space: "screenshot", frame });
  a.equal(page.frameId, frame);
  a.deepEqual(page.nodes[0].bounds, { x: 0, y: 1, width: 13, height: 5 });
  a.deepEqual(page.nodes[1].bounds, { x: 0, y: 0, width: 18, height: 10 });
  a.equal(page.nodes[2].bounds, null);
  const item = await run({
    action: "element",
    id: 0,
    frame,
    space: "screenshot",
  });
  a.deepEqual(item.element.bounds, page.nodes[0].bounds);
});
test("invalid spaces and missing, replaced or expired frame cannot issue a new tree read", async (ctx) => {
  ctx.mock.timers.enable({ apis: ["Date"], now: 1700000000000 });
  const { run, shot, calls } = fixture();
  const action = "tree",
    space = "screenshot";
  await a.rejects(run({ action, space: "normalized" }), /BAD_SPACE/);
  await a.rejects(run({ action, space }), /FRAME_REQUIRED/);
  const frame = await shot(),
    fresh = await shot();
  await a.rejects(run({ action, space, frame }), /STALE_FRAME/);
  await a.rejects(
    run({ action, space: "window", frame: fresh }),
    /BAD_FRAME_SPACE/,
  );
  ctx.mock.timers.tick(30000);
  await a.rejects(run({ action, space, frame: fresh }), /STALE_FRAME/);
  a.ok(!calls.some((x) => x.endsWith("/GetTree")));
});
test("a moved window cannot project old nodes or commit a mixed-geometry snapshot", async () => {
  const { win, run, move } = fixture();
  const original = await run({ action: "tree" });
  win.bounds.y++;
  await a.rejects(
    run({ action: "find", space: "window", snapshotId: original.snapshotId }),
    /STALE_SNAPSHOT/,
  );
  move();
  await a.rejects(
    run({ action: "tree", refresh: true, bounds: true }),
    /WINDOW_CHANGED/,
  );
});
test("reserved scrolling fails before any RPC, including the first step in a batch", async () => {
  const { calls, run } = fixture();
  const step = { action: "scroll-into-view", snapshotId: "s", id: "0" };
  for (const request of [
    step,
    { action: "run", steps: [{ action: "click", x: 10, y: 10 }, step] },
  ]) {
    await a.rejects(
      run(request),
      (e: unknown) =>
        e instanceof Fault &&
        e.code === "UNSUPPORTED" &&
        (e.details as Obj).dispatched === false,
    );
  }
  a.deepEqual(calls, []);
});
