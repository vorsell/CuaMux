import a from "node:assert/strict";
import { test } from "node:test";
import { indexTree } from "../src/tree.ts";
import { compareTrees } from "../src/tree-diff.ts";
import { renderDiff } from "../src/tree-diff-render.ts";
import { decodeSnapshot } from "../src/tc/accessibility.ts";
import { cfg } from "../src/backend.ts";
import type { Obj } from "../src/core.ts";
function tree(nodes: Obj[], truncated: boolean | undefined = false, start = 0) {
  return indexTree(
    decodeSnapshot(
      {
        snapshotId: "id" + start,
        truncated,
        nodes: nodes.map((n, i) => ({
          role: "button",
          elementId: String(i + start),
          ...n,
        })),
      },
      5000,
    ),
  );
}
test("inserting a sibling and replacing IDs does not rename other buttons", () => {
  const nodes = ["ok", "cancel", "apply"].map((name) => ({ name }));
  const diff = compareTrees(
    tree(nodes),
    tree([{ name: "help" }, ...nodes]),
    {},
  );
  a.deepEqual(diff.summary, { added: 1, removed: 0, changed: 0, ambiguous: 0 });
  a.equal(
    compareTrees(tree(nodes), tree(nodes, false, 50), {}).changes.length,
    0,
  );
});
test("rename, state, value and parent changes use matched parents and ignore order of flags", () => {
  const prev = tree([
    { name: "a" },
    { name: "Go", depth: 1, states: ["x", "y"] },
    { name: "move", depth: 1 },
    { name: "b" },
  ]);
  const after = tree(
    [
      { name: "a" },
      { name: "Stop", depth: 1, states: ["y", "x"], value: "new" },
      { name: "b" },
      { name: "move", depth: 1 },
    ],
    false,
    10,
  );
  const result = compareTrees(prev, after, { node: "0" });
  a.equal(result.summary.changed, 2);
  a.deepEqual(Object.keys(result.changes[0].fields!), ["name", "value"]);
  a.deepEqual(result.changes[1].fields?.parentId, { before: "0", after: "12" });
});
test("unresolved duplicates, partial coverage and password changes are conservative", () => {
  const duplicates = [{ name: "same" }, { name: "same" }];
  a.ok(
    compareTrees(tree(duplicates), tree([duplicates[0]]), {}).summary
      .ambiguous > 0,
  );
  const old = tree([
    { name: "Password", role: "password", value: "private" },
    { name: "lost" },
  ]);
  const fresh = tree(
    [{ name: "Password", role: "password", value: "different" }],
    true,
  );
  const r = compareTrees(old, fresh, {});
  a.deepEqual(r.summary, { added: 0, removed: 0, changed: 0, ambiguous: 1 });
  a.equal(r.changes[0].reason, "coverage");
  a.doesNotMatch(
    JSON.stringify(renderDiff(old, fresh, {}, cfg.accessibility)),
    /private|different/,
  );
});
test("bounds opt-in, summary, paths, clipping and paged diffs honor output budget", () => {
  const nodes = Array.from({ length: 40 }, (_, i) => ({
    name: "item" + i,
    value: "x".repeat(1000),
    bounds: { x: 0, width: 3, height: 3 },
  }));
  const old = tree(nodes),
    fresh = tree(
      nodes.map((n) => ({ ...n, bounds: { ...n.bounds, x: 5 } })),
      false,
      50,
    );
  a.equal(compareTrees(old, fresh, {}).changes.length, 0);
  const config = { ...cfg.accessibility, maxOutputChars: 2048 };
  const summary = renderDiff(
    old,
    fresh,
    { summary: true, bounds: true },
    config,
  );
  a.equal(summary.summary.changed, 40);
  a.ok(!("changes" in summary));
  let offset = 0;
  do {
    const r = renderDiff(
      old,
      fresh,
      { offset, path: true, bounds: true },
      config,
    );
    a.ok(JSON.stringify(r).length <= 2048);
    if (!("changes" in r)) throw Error("page missing");
    a.equal(r.changes[0].oldId, String(offset));
    a.deepEqual(r.changes[0].path, [String(50 + offset)]);
    offset += r.changes.length;
    if (r.nextOffset === undefined) break;
    a.equal(r.nextOffset, offset);
  } while (offset < 40);
  a.equal(offset, 40);
});
test("concurrent rename and removal use neighboring anchors, while missing coverage stays explicit", () => {
  const make = (name: string, y: number) => ({
    name,
    bounds: { x: 0, y, width: 20, height: 22 },
  });
  const rows = ["first", "old", "third", "removed"].map((name, i) =>
    make(name, i * 24),
  );
  const old = tree(rows),
    fresh = tree([rows[0], make("new", 24), rows[2]], true);
  const r = renderDiff(old, fresh, {}, cfg.accessibility);
  a.equal(r.summary.changed, 1);
  if (!("changes" in r)) throw Error("expected rows");
  a.equal(r.changes[1].candidate, "removed");
  const complete = tree([rows[0], make("new", 24), rows[2]]);
  a.equal(compareTrees(old, complete, {}).summary.removed, 1);
});
