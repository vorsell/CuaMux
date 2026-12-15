import { test } from "node:test";
import a from "node:assert/strict";
import { decodeSnapshot } from "../src/tc/accessibility.ts";
import { indexTree as index, renderTree, validateTree } from "../src/tree.ts";
import { cfg } from "../src/backend.ts";
import type { Obj } from "../src/core.ts";

const indexTree = (v: Obj, n: number) => index(decodeSnapshot(v, n));
const c = cfg.accessibility;
const page = (nodes: Obj[], q: Obj = {}, overrides: Obj = {}) =>
  renderTree(
    indexTree({ snapshotId: "s", nodes }, 5000),
    { action: "tree", ...q },
    { ...c, ...overrides },
  ) as Obj & { nodes: Obj[]; continuations: Obj[] };
const wide: Obj[] = [
  { elementId: "0", role: "window" },
  ...Array.from({ length: 100 }, (_, i) => ({
    elementId: String(i + 1),
    parentId: "0",
    depth: 1,
    name: "Item " + i,
    role: "button",
    states: ["enabled"],
  })),
];

test("page the remaining children of exactly one parent without losing id zero", () => {
  const first = page(wide);
  a.equal(first.nodes.length, 51);
  a.deepEqual(first.continuations, [
    { node: "0", offset: 50, remaining: 50, reason: "children" },
  ]);
  const next = page(wide, { node: 0, offset: 50, count: 50 });
  a.equal(next.nodes[1].name, "Item 50");
  a.equal(next.nodes.at(-1)?.id, "100");
  a.equal(next.outputTruncated, false);
  a.equal(first.sourceTruncated, null);
  a.equal(
    page(
      wide.slice(1).map(({ parentId, ...n }) => n),
      { offset: 95, count: 5 },
    ).nodes.length,
    5,
  );
});
test("depth and per-parent limits, single-child folding and raw path", () => {
  const deep = Array.from({ length: 23 }, (_, i) => ({
    elementId: String(i),
    depth: i,
    role: i === 22 ? "button" : "group",
    name: i === 22 ? "Confirm" : "",
  }));
  const raw = page(deep, { raw: true, depth: 3 });
  a.equal(raw.nodes.length, 4);
  a.equal(raw.continuations[0].node, "3");
  a.equal(raw.continuations[0].reason, "depth");
  const collapsed = page(deep);
  a.equal(collapsed.nodes.length, 1);
  a.equal(collapsed.nodes[0].rawDepth, 22);
  const tail = page(deep, { node: "21" });
  a.equal(tail.nodes[1].relativeDepth, 1);
  const match = page(deep, {
    action: "find",
    name: "firm",
    path: true,
    interactive: true,
    node: "5",
  });
  a.equal(match.matches, 1);
  a.equal(match.searchComplete, false);
  a.deepEqual(
    match.nodes[0].path,
    deep.map((n) => n.elementId),
  );
  a.equal(page(deep, { action: "find", name: "firm", exact: true }).matches, 0);
  a.equal(
    page(deep, { action: "find", name: "confirm", exact: true, role: "Button" })
      .matches,
    1,
  );
});
test("node and JSON limits retain a continuation at every unfinished branch", () => {
  const tree = [...wide, { elementId: "next", role: "button" }];
  const slim = page(tree, { maxNodes: 3 });
  a.deepEqual(
    slim.continuations.map((n) => [n.node, n.offset, n.reason]),
    [
      ["0", 2, "nodes"],
      [undefined, 1, "nodes"],
    ],
  );
  const chars = page(tree, {}, { maxOutputChars: 2048 });
  a.ok(JSON.stringify(chars).length <= 2048);
  a.equal(chars.continuations[0].reason, "chars");
  const rest = page(tree, { node: 0, offset: chars.continuations[0].offset });
  a.equal(
    Number(rest.nodes[1].id),
    Number(chars.nodes.filter((n) => n.parentId === "0").at(-1)?.id) + 1,
  );
  const r = page(wide, {
    action: "find",
    name: "ITEM",
    role: "button",
    state: ["Enabled"],
    count: 4,
    offset: 90,
  });
  a.equal(r.nextOffset, 94);
  a.equal(r.matches, 100);
});
test("full text search, masked secrets, Unicode text pagination", () => {
  const rows = [
    { elementId: "1", name: "name", value: "😀".repeat(250) + "End" },
    { elementId: "2", role: "password", value: "hidden" },
  ];
  a.equal(page(rows, { action: "find", value: "End" }).matches, 1);
  a.equal(page(rows, { action: "find", value: "hidden" }).matches, 0);
  const detail = page(rows, {
    action: "element",
    id: 1,
    text: true,
    offset: 249,
    count: 2,
  });
  a.equal(detail.text, "😀E");
  a.equal(detail.nextOffset, 251);
  a.equal(
    page(rows, { action: "element", id: 1, text: true, field: "name" }).text,
    "name",
  );
  a.equal(page(rows).nodes[0].valueLength, 253);
  a.equal(page(rows).outputTruncated, true);
});
test("malformed trees, stale ids and invalid limits fail closed", () => {
  a.throws(
    () => indexTree({ snapshotId: "s", nodes: [wide[0], wide[0]] }, 3),
    /BAD_TREE/,
  );
  a.throws(() => page([wide[1]]), /BAD_TREE_PARENT/);
  a.throws(() => page(wide, { node: "no" }), /ELEMENT_NOT_FOUND/);
  a.throws(
    () => validateTree({ action: "find", snapshotId: "id", refresh: true }),
    /SNAPSHOT_CONFLICT/,
  );
  a.throws(() => validateTree({ action: "tree", maxNodes: 0 }), /BAD_NUMBER/);
  a.equal(
    indexTree({ snapshotId: "s", nodes: wide }, wide.length).sourceTruncated,
    true,
  );
  a.equal(page([]).captured, 0);
});
