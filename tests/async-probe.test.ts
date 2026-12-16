import { test } from "node:test";
import a from "node:assert/strict";
import { setImmediate as flush } from "node:timers/promises";
import { Desktop } from "../src/desktop.ts";
import { cfg } from "../src/backend.ts";
import { Fault, type Obj } from "../src/core.ts";
import { setup } from "./fixture.ts";
import { validateAccessibility } from "../src/accessibility.ts";
import { probeMode } from "../src/probe-manager.ts";
import { coverage } from "../src/tree-coverage.ts";
import { indexTree } from "../src/tree.ts";
import { decodeSnapshot } from "../src/tc/accessibility.ts";

const end = () => Date.now() + 10000;
function fixture() {
  const { s, win } = setup(),
    t = s.target!;
  const reads: {
    ms: number;
    nodes: unknown;
    resolve: (value: Obj) => void;
    reject: (e: Error) => void;
  }[] = [];
  const d = new Desktop(
    async (method, args, ms) => {
      if (method.endsWith("ListWindows")) return { windows: [win] };
      if (method.endsWith("Screenshot"))
        return {
          format: "IMAGE_FORMAT_JPEG",
          image: "ZmFrZQ==",
          imageSize: { width: 100, height: 50 },
        };
      a.ok(method.endsWith("/GetTree"));
      return new Promise<Obj>((resolve, reject) =>
        reads.push({ ms, nodes: args.maxNodes, resolve, reject }),
      );
    },
    undefined,
    { ...cfg, accessibility: { ...cfg.accessibility, probeWaitMs: 0 } },
  );
  const finish = (i: number, role = "button") =>
    reads[i].resolve({
      window: win.ref,
      snapshotId: "private-" + i,
      nodes: [
        { elementId: "1", role, name: "private name", value: "private value" },
      ],
    });
  const run = (q: Obj) => d.execute(s, q, end()) as Promise<Obj>;
  return { s, t, d, run, finish, reads };
}
test("background probes allow info, screenshots and release, and coalesce by window", async () => {
  const { d, t, reads, finish, run } = fixture();
  const first = await d.probeBound(t, end());
  a.equal(first?.status, "pending");
  a.equal(reads[0].ms, 8000);
  a.equal((await d.probeBound({ ...t }, end()))?.source, "shared");
  a.equal(reads.length, 1);
  a.equal(
    ((await run({ action: "info" })).accessibility as Obj).status,
    "pending",
  );
  a.ok((await run({ action: "shot" })).frame);
  finish(0, "titlebar");
  await flush();
  const cached = (await run({ action: "info", diagnostic: true }))
    .accessibility as Obj;
  a.equal(cached.status, "limited");
  a.equal(cached.coverage, "window");
  a.equal(cached.firstGetTree, true);
  a.equal(cached.timeoutMs, 8000);
  a.equal(typeof cached.rpcMs, "number");
  a.equal(typeof cached.parseMs, "number");
  a.doesNotMatch(JSON.stringify(cached), /private/);
  a.equal(reads.length, 1);
});
test("a formal read drains a pending probe, fetches once and owns the latest summary", async () => {
  const { d, t, reads, finish, run } = fixture();
  await d.probeBound(t, end());
  const formal = run({ action: "tree", refresh: true });
  await flush();
  a.equal(reads.length, 1);
  finish(0, "titlebar");
  await flush();
  a.equal(reads.length, 2);
  a.equal(reads[1].nodes, cfg.accessibility.fetchMaxNodes);
  const shared = await d.probeBound(t, end());
  a.equal(shared?.status, "pending");
  finish(1);
  a.equal((await formal).captured, 1);
  const summary = await d.probeBound(t, end());
  a.equal(summary?.source, "snapshot");
  a.equal(summary?.coverage, "interactive");
  a.equal(reads.length, 2);
});
test("detached probes never republish results after gone, last release, input or shutdown", async () => {
  for (const action of [
    "gone",
    "release",
    "invalidate",
    "close",
    "disappeared",
  ]) {
    const { d, t, finish } = fixture();
    await d.probeBound(t, end());
    if (action === "disappeared") d.ax!.observe([]);
    if (action === "gone") d.ax!.gone(t);
    if (action === "release") d.ax!.sweep(new Map());
    if (action === "invalidate") d.ax!.invalidate(t);
    if (action === "close") d.ax!.close();
    finish(0);
    await flush();
    a.equal((await d.probeBound(t, end(), "info"))?.status, "unknown", action);
  }
});
test("first backend read, timeout, command override, manual and off", async () => {
  const { d, t, reads, finish } = fixture();
  a.equal((await d.probeBound(t, end(), "skip"))?.status, "unknown");
  const first = d.probeBound(t, end(), "sync");
  a.ok(reads[0].ms > 2700 && reads[0].ms <= 3000);
  reads[0].reject(new Fault("RPC_TIMEOUT"));
  a.equal((await first)?.status, "timeout");
  const manual = d.probeBound(t, end(), "manual");
  a.ok(reads[1].ms > 1200 && reads[1].ms <= 1500);
  finish(1);
  await manual;
  const custom = d.probeBound(t, end(), "manual", { probeTimeoutMs: 4123 });
  a.ok(reads[2].ms > 4000 && reads[2].ms <= 4123);
  finish(2);
  await custom;
  a.equal(
    probeMode({ action: "acquire", target: "X", probeMode: "off" }),
    "skip",
  );
  for (const q of [
    { action: "info", probeMode: "async" },
    { action: "info", probeTimeoutMs: 500 },
    { action: "target", forceProbe: true, probeMode: "async" },
    { action: "target", probeMode: "bogus" },
    { action: "target", probeTimeoutMs: -1 },
  ])
    a.throws(() => probeMode(q));
  for (const invalid of [
    { probeMode: "bad" },
    { probeWaitMs: -1 },
    { asyncProbeTimeoutMs: 0 },
    { firstProbeTimeoutMs: 99 },
  ])
    a.throws(() =>
      validateAccessibility({
        ...cfg.accessibility,
        ...invalid,
      } as typeof cfg.accessibility),
    );
});
test("a formal tree can be the first call, background failure stays observable", async () => {
  const { d, t, reads, finish, run } = fixture();
  const formal = run({ action: "tree" });
  await flush();
  finish(0);
  await formal;
  const second = d.probeBound({ ...t, epoch: "other" }, end(), "sync");
  a.ok(reads[1].ms <= 1500);
  reads[1].reject(new Fault("ACCESS_DENIED"));
  a.equal((await second)?.status, "access_denied");
  const next = { ...t, pid: 44 };
  await d.probeBound(next, end());
  reads[2].reject(new Fault("RPC_TIMEOUT"));
  await flush();
  a.equal((await d.probeBound(next, end(), "info"))?.status, "timeout");
});
test("title ancestry takes precedence over localized labels and actions without hiding nodes", () => {
  const classify = (nodes: Obj[]) =>
    coverage(
      indexTree(
        decodeSnapshot(
          {
            snapshotId: "s",
            nodes: nodes.map((n, i) => ({ elementId: String(i), ...n })),
          },
          50,
        ),
      ),
    );
  const bar = [
    { role: "title_bar", name: "demo", value: "demo", actions: ["press"] },
    ...["menu_item", "button", "button", "button"].map((role) => ({
      role,
      depth: 1,
      name: "Save",
    })),
  ];
  const partial = classify(bar);
  a.equal(partial.status, "limited");
  a.equal(partial.titleBarNodes, 5);
  a.equal(partial.contentNodes, 0);
  a.equal(
    classify([...bar, { role: "menu_item", name: "File" }]).coverage,
    "interactive",
  );
  a.equal(
    classify([...bar, { role: "static_text", name: "Hello" }]).coverage,
    "content",
  );
  a.equal(classify([{ role: "pane" }]).coverage, "unknown");
  a.equal(classify([]).coverage, "none");
});
