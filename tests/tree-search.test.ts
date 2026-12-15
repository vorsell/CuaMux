import a from "node:assert/strict";
import { test } from "node:test";
import { cfg } from "../src/backend.ts";
import { Desktop } from "../src/desktop.ts";
import { obj, type Obj } from "../src/core.ts";
import { setup } from "./fixture.ts";
function fixture(timeout = 2000) {
  const { win, s } = setup(),
    stats = { lists: 0, trees: 0 };
  const d = new Desktop(
    async (method, args): Promise<Obj> => {
      if (method.endsWith("ListWindows")) {
        stats.lists++;
        return { windows: [win] };
      }
      stats.trees++;
      return {
        window: args.window,
        snapshotId: "s",
        nodes: [
          { elementId: "0", role: "group" },
          {
            elementId: "1",
            depth: 1,
            name: "Hello",
            value: "x".repeat(350) + "42%",
            role: "button",
          },
          {
            elementId: "2",
            depth: 1,
            name: "hello",
            value: "99%",
            role: "button",
          },
          { elementId: "3", name: "HELLO", role: "password", value: "private" },
          { elementId: "4", name: "a".repeat(12000) + "!" },
        ],
      };
    },
    undefined,
    {
      ...cfg,
      accessibility: { ...cfg.accessibility, regexTimeoutMs: timeout },
    },
  );
  return {
    stats,
    run: async (q: Obj) =>
      obj(await d.execute(s, { action: "find", ...q }, Date.now() + 5000)),
  };
}
test("worker matches full masked fields with scope, filters, case and pagination", async () => {
  const { run, stats } = fixture();
  const opts = {
    regex: true,
    name: "^hello$",
    value: "[0-9]+%$",
    role: "button",
    count: 1,
  };
  const result = await run(opts);
  a.equal(result.matches, 2);
  a.equal(result.nextOffset, 1);
  const page = await run({
    ...opts,
    node: "0",
    offset: 1,
    snapshotId: result.snapshotId,
  });
  a.equal((page.nodes as Obj[])[0].id, "2");
  a.equal((await run({ ...opts, caseSensitive: true })).matches, 1);
  a.equal(
    (await run({ name: "HELLO", exact: true, caseSensitive: true })).matches,
    1,
  );
  a.equal((await run({ value: "private", regex: true })).matches, 0);
  a.equal(stats.trees, 1);
});
test("bad patterns and option conflicts reject whole workflows before dispatch", async () => {
  const { run, stats } = fixture();
  for (const bad of [
    { name: "(" },
    { name: "x", exact: true },
    { name: "x".repeat(513) },
    { role: "button" },
  ])
    await a.rejects(
      run({
        action: "run",
        steps: [{ action: "tree" }, { action: "find", regex: true, ...bad }],
      }),
      /INVALID_REGEX|BAD_REGEX_OPTIONS|REGEX_TOO_LONG/,
    );
  a.equal(stats.lists, 0);
});
test("slow worker terminates without blocking manager and next search recovers", async () => {
  const { run } = fixture(100);
  let ticked = false;
  setTimeout(() => {
    ticked = true;
  }, 10);
  await a.rejects(run({ regex: true, name: "^(a+)+$" }), /REGEX_TIMEOUT/);
  a.ok(ticked);
  a.equal((await fixture().run({ regex: true, name: "^hello$" })).matches, 3);
});
