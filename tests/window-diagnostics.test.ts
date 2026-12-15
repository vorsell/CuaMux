import { test } from "node:test";
import a from "node:assert/strict";
import { obj } from "../src/core.ts";
import { setup } from "./fixture.ts";
test("diagnostic info reuses normal reads and keeps TC geometry and verified native state", async () => {
  let reads = 0;
  const { run, stats, win } = setup({
    bind: () => ({
      verify: () => true,
      change: async () => ({}),
      read: () => {
        reads++;
        return {
          state: "minimized",
          focused: false,
          onScreen: false,
          pointerInside: true,
          bounds: { x: 2, y: 0, width: 100, height: 150 },
        };
      },
    }),
  });
  const ordinary = obj(await run({ action: "info" }));
  a.equal("diagnostic" in ordinary, false);
  const { diagnostic, ...output } = obj(
    await run({ action: "info", diagnostic: true }),
  );
  a.deepEqual(output, ordinary);
  a.deepEqual(output.bounds, win.bounds);
  a.equal(output.focused, false);
  a.equal(output.onScreen, false);
  a.equal(output.pointerInside, true);
  const details = obj(diagnostic);
  a.equal(details.native, "verified");
  const diff = obj(details.differences);
  a.deepEqual(diff.focused, { tc: true, win32: false, used: "win32" });
  a.equal(obj(diff.bounds).used, "tc");
  a.equal(obj(diff.onScreen).used, "both");
  a.equal(obj(details.sources).pointerInside, "win32");
  a.doesNotMatch(JSON.stringify(details), /Demo|Test.exe/);
  a.equal(stats.lists, 2);
  a.equal(reads, 2);
});
test("unverified and missing native bindings keep TC values and unknown pointer", async () => {
  for (const bound of [false, true]) {
    const { run } = setup(
      bound
        ? {
            bind: () => ({
              verify: () => false,
              read: () => {
                throw Error("unexpected read");
              },
              change: async () => ({}),
            }),
          }
        : undefined,
    );
    const w = obj(await run({ action: "info", diagnostic: true })),
      d = obj(w.diagnostic);
    a.equal(w.focused, true);
    a.equal(w.pointerInside, null);
    a.equal(d.native, bound ? "unverified" : "unavailable");
    a.deepEqual(d.differences, {});
    a.equal(obj(d.sources).pointerInside, "unknown");
    a.equal(obj(d.sources).state, "tc");
  }
});
test("reject diagnostics on actions other than info before executing a batch", async () => {
  const { run, stats } = setup();
  await a.rejects(
    run({ action: "info", diagnostic: "true" }),
    /BAD_DIAGNOSTIC_ACTION/,
  );
  await a.rejects(
    run({
      action: "run",
      steps: [{ action: "info" }, { action: "shot", diagnostic: true }],
    }),
    /BAD_DIAGNOSTIC_ACTION/,
  );
  a.equal(stats.lists, 0);
});
