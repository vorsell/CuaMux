import { test } from "node:test";
import a from "node:assert/strict";
import { integrity, privileges, type ProcessReader } from "../src/privilege.ts";
import { Registry } from "../src/core.ts";
import { defaults } from "./fixture.ts";
import { decodeSnapshot } from "../src/tc/accessibility.ts";
import { indexTree } from "../src/tree.ts";
import { coverage } from "../src/tree-coverage.ts";

test("integrity uses the executor and target, distinguishes unknown, keeps evidence diagnostic", () => {
  const read: ProcessReader = (pid) => {
    if (pid === 5)
      return {
        pid,
        level: "unknown",
        reason: "access_denied",
        failedAt: "open_token",
      };
    const rid = pid === 7 ? 0x3000 : 0x2000;
    return { pid, level: integrity(rid), rid, created: "123" };
  };
  a.equal(privileges(read, 6, 7).relation, "lower");
  a.equal(privileges(read, 7, 6).relation, "higher");
  a.equal(privileges(read, 7, 7).relation, "equal");
  a.equal(privileges(read, 6, 5).relation, "unknown");
  a.equal(privileges(read, 6, 5).target?.reason, "access_denied");
  a.doesNotMatch(JSON.stringify(privileges(read, 6, 5)), /failedAt/);
  a.match(JSON.stringify(privileges(read, 6, 5, true)), /open_token/);
  a.equal(privileges(read).executor, null);
  a.equal(privileges(undefined, 7, 6).relation, "unknown");
  a.doesNotMatch(JSON.stringify(privileges(read, 6, 7)), /123"|created|rid/);
  a.match(JSON.stringify(privileges(read, 6, 7, true)), /created/);
});
test("lease duration survives renewals, expired and foreign instances fail closed", async () => {
  let now = 0;
  const r = new Registry(900000, () => now);
  for (const bad of [0, 1.5, 86401])
    a.throws(() => r.acquire({ ...defaults, leaseSeconds: bad }));
  const custom = r.acquire({ ...defaults, leaseSeconds: 3600 });
  const normal = r.acquire({ ...defaults, context: "ordinary" });
  a.equal(custom.expires, 3600000);
  a.equal(normal.leaseSeconds, 900);
  now = 1000;
  const l = await r.use(custom, async (_s, lease) => lease);
  a.equal(l.expires, 3601000);
  now = 900000;
  r.sweep();
  a.equal(r.items.size, 1);
  a.equal(r.list()[0].leaseSeconds, 3600);
  await a.rejects(
    new Registry(900000).use(custom, async () => 0),
    /SESSION_EXPIRED/,
  );
  now = l.expires;
  r.sweep();
  a.equal(r.items.size, 0);
});
test("flattened caption hints do not depend on labels or button count and never remove nodes", () => {
  const tree = (nodes: object[]) =>
    indexTree(
      decodeSnapshot(
        {
          snapshotId: "s",
          nodes: nodes.map((n, i) => ({
            elementId: String(i),
            role: "button",
            name: "Save",
            ...n,
          })),
        },
        50,
      ),
    );
  const system = [
    { attributes: { automationId: "Minimize" } },
    { nativeRole: "WindowCloseButton" },
  ];
  const partial = tree(system);
  a.equal(coverage(partial).coverage, "window");
  a.equal(partial.nodes.length, 2);
  a.equal(
    coverage(tree([...system, { name: "Custom" }])).coverage,
    "interactive",
  );
  a.equal(coverage(tree([{}, {}, {}])).coverage, "interactive");
  const bounds = { x: 0, y: 0, width: 900, height: 600 };
  a.equal(
    coverage(
      tree([
        { role: "window", bounds },
        ...[800, 850].map((x) => ({
          bounds: { x, y: 0, width: 50, height: 30 },
        })),
      ]),
    ).coverage,
    "window",
  );
});
test("sparse VS Code caption strip uses bound window geometry and preserves the later document root", () => {
  const box = { x: 359, y: 140, width: 1202, height: 801 };
  const buttons = [1423, 1468, 1514].map((x, i) => ({
    elementId: String(i),
    role: "button",
    depth: 5,
    states: ["enabled"],
    name: "unrelated",
    bounds: { x, y: 141, width: i ? 46 : 45, height: 33 },
  }));
  const source = { snapshotId: "s", nodes: buttons };
  const partial = coverage(indexTree(decodeSnapshot(source, 30), box));
  a.equal(partial.status, "limited");
  a.equal(partial.coverage, "window");
  a.equal(partial.interactiveContentNodes, 0);
  const full = indexTree(
    decodeSnapshot(
      {
        ...source,
        nodes: [
          ...buttons,
          {
            elementId: "3",
            depth: 8,
            role: "document",
            name: "sample",
            bounds: box,
          },
          { elementId: "4", depth: 9, role: "button", name: "Find" },
        ],
      },
      30,
    ),
    box,
  );
  a.equal(full.byId.get("3")?.parentId, undefined);
  a.equal(coverage(full).interactiveContentNodes, 1);
  a.equal(
    coverage(indexTree(decodeSnapshot(source, 30), { ...box, x: 0 })).coverage,
    "interactive",
  );
});
