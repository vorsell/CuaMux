import { test } from "node:test";
import a from "node:assert/strict";
import { Results } from "../src/results.ts";
import { present, validateOutput } from "../src/output.ts";
import { obj, type Obj } from "../src/core.ts";
import { setup } from "./fixture.ts";

const scope = { owner: "a".repeat(64), context: "A" };
const config = { pageChars: 256, cacheSeconds: 30, maxResults: 2, cacheMiB: 1 };
const regex = { maxRegexLength: 512, regexTimeoutMs: 2500 };
function fixture() {
  let now = 1000;
  const store = new Results(config, regex, () => now);
  const save = (text: string, custom = scope) =>
    obj(store.save(custom, "info", text, true)).resultId as string;
  const request = async (q: Obj = {}, custom = scope) =>
    obj(await store.request(custom, q, Date.now() + 4000));
  return { store, save, request, advance: (ms: number) => (now += ms) };
}
test("page-local code point offsets, clipped boundaries, fixed width and final short page", async () => {
  const { save, request } = fixture();
  const second = "🦊界".repeat(128);
  const id = save("中".repeat(255) + "🧩" + second + "z");
  a.equal((await request({ id })).totalChars, 513);
  a.equal((await request({ id, page: 2 })).text, second);
  const slice = await request({ id, page: 2, offset: 3, count: 4 });
  a.equal(slice.page, 2);
  a.equal(slice.text, "界🦊界🦊");
  a.equal(slice.nextOffset, 7);
  a.equal((await request({ id, page: 2, offset: 255, count: 50 })).text, "界");
  a.equal((await request({ id, page: 3 })).text, "z");
  for (const invalid of [
    { page: 0 },
    { page: 4 },
    { page: 3, offset: 2 },
    { count: 0 },
    { offset: -1 },
  ]) {
    await a.rejects(request({ id, ...invalid }), /BAD_NUMBER/);
  }
});
test("full search can cross boundaries, scoped hits keep their original page and offset", async () => {
  const { save, request } = fixture();
  const id = save("x".repeat(255) + "🦊Edge a.b A.B");
  const hits = async (q: Obj) => (await request({ id, ...q })).hits as Obj[];
  a.deepEqual(await hits({ search: "🦊edge" }), [
    { page: 1, offset: 255, length: 5, text: "🦊Edge" },
  ]);
  a.deepEqual(await hits({ search: "🦊Edge", page: 1 }), []);
  a.deepEqual(await hits({ search: "edge", caseSensitive: true }), []);
  a.equal((await hits({ page: 2, search: "a.b" })).length, 2);
  a.equal(
    (await hits({ page: 2, search: "a.b", offset: 4, count: 4 }))[0].offset,
    5,
  );
  a.equal((await hits({ search: "A[.]B$", regex: true }))[0].offset, 9);
  a.equal((await hits({ search: "." })).length, 2);
  await a.rejects(request({ id, regex: true, search: "(" }), /INVALID_REGEX/);
  await a.rejects(
    request({ id, regex: true, search: "X".repeat(513) }),
    /REGEX_TOO_LONG/,
  );
  await a.rejects(request({ id, caseSensitive: true }), /SEARCH_REQUIRED/);
  await a.rejects(
    request({ id, search: "x", offset: 1 }),
    /SEARCH_PAGE_REQUIRED/,
  );
  const first = await request({ id, search: "x" });
  a.ok(first.nextSkip);
  a.equal(
    (await hits({ search: "x", skip: first.nextSkip }))[0].offset,
    first.nextSkip,
  );
});
test("identities, scope, LRU refresh, expiry, drop and scoped clear", async () => {
  const { save, request, advance } = fixture();
  const other = { ...scope, context: "a" };
  const first = save("test"),
    second = save("test"),
    foreign = save("test", other);
  await a.rejects(request({ id: first }, other), /RESULT_NOT_FOUND/);
  await a.rejects(
    request({ drop: first }, { ...scope, owner: "b".repeat(64) }),
    /RESULT_NOT_FOUND/,
  );
  await request({ id: first });
  const third = save("test");
  a.notEqual(second, third);
  await a.rejects(request({ id: second }), /RESULT_NOT_FOUND/);
  a.equal((await request({ drop: first })).removed, 1);
  a.equal((await request({ clear: true })).removed, 1);
  a.equal((await request({ id: foreign }, other)).text, "test");
  await a.rejects(request({ drop: third, clear: true }), /BAD_RESULT_OPTIONS/);
  advance(30000);
  await a.rejects(request({ id: foreign }, other), /RESULT_NOT_FOUND/);
  a.deepEqual((await request({}, other)).results, []);
});
test("global eviction, bounded oversized response and empty page", async () => {
  const { store, save, request } = fixture();
  const id = save("x".repeat(300000));
  const other = save("x".repeat(300000), { ...scope, context: "b" });
  await a.rejects(request({ id }), /RESULT_NOT_FOUND/);
  a.equal(obj(store.save(scope, "run", "z".repeat(550000))).cached, false);
  a.equal(
    (await request({ id: other }, { ...scope, context: "b" })).count,
    256,
  );
  a.equal((await request({ id: save("") })).count, 0);
});
test("compact window view preserves full pipeline data, paged mode never caches image or key payloads", async () => {
  const { store, request } = fixture();
  const windows = [
    {
      id: "a",
      pid: 10,
      app: "app",
      title: "Hello\nworld",
      state: "WINDOW_STATE_NORMAL",
      bounds: { x: 1 },
    },
  ];
  const q = { ...scope, action: "windows", output: "auto" };
  const result = present(store, q, windows);
  a.equal(result.data, windows);
  a.equal(obj(result.view).text, "- [a] 10 app NORMAL Hello world");
  a.deepEqual((await request()).results, []);
  a.equal(present(store, { action: "windows" }, windows).data, windows);
  const raw = [
    {
      snapshot: { image: "secret", format: "jpeg" },
      token: "secret",
      reply: "B".repeat(300),
    },
  ];
  const auto = present(store, { ...q, action: "run" }, raw);
  a.equal(auto.data, raw);
  a.equal(obj(auto.view).totalPages, 2);
  const id = obj(
    present(store, { ...q, action: "run", output: "paged" }, raw).data,
  ).resultId;
  a.equal(((await request({ id, search: "secret" })).hits as Obj[]).length, 0);
  for (const action of ["acquire", "result", "shot", "release", "tree"])
    a.throws(
      () => validateOutput({ action, output: "auto" }),
      /BAD_OUTPUT_MODE/,
    );
});
test("summary counts skipped steps, preserves error position and never repeats completed input", async () => {
  const { run, calls } = setup();
  const steps = [
    { action: "click", x: 10, y: 20 },
    { action: "info", when: { focused: false } },
    { action: "shot" },
  ];
  const summary = obj(await run({ action: "run", summary: true, steps }));
  a.equal(summary.completed, 2);
  a.equal(summary.skipped, 1);
  a.equal(summary.total, 3);
  a.equal(summary.failed, 0);
  a.ok(!JSON.stringify(summary).includes("ZmFrZQ"));
  a.equal(calls.length, 2);
  await a.rejects(
    run({
      action: "run",
      summary: true,
      steps: [...steps, { action: "click", x: -1, y: 2 }],
    }),
    (e: { details: Obj }) => {
      a.equal(e.details.step, 4);
      a.equal(e.details.completed, 2);
      a.equal(e.details.skipped, 1);
      return true;
    },
  );
  a.equal(calls.length, 4);
  await a.rejects(
    run({ action: "run", summary: true, steps: [...steps, { action: "bad" }] }),
    (e: { details: Obj }) => {
      a.equal(e.details.step, 4);
      a.equal(e.details.completed, 0);
      a.equal(e.details.dispatched, false);
      return true;
    },
  );
  a.equal(calls.length, 4);
});
