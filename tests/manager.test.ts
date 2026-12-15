import { strict as a } from "node:assert";
import { test } from "node:test";
import { Registry, Locks } from "../src/core.ts";
import { defaults } from "./fixture.ts";
import { resolveOwner, readScope, ownerDigest } from "../src/scope.ts";

test("credentials: instance, lease, secret and expiry", async () => {
  let t = 0;
  const r = new Registry(100, () => t);
  const c = r.acquire(defaults);
  for (const change of [
    { instance: "bad" },
    { lease: "bad" },
    { token: "x".repeat(64) },
  ]) {
    await a.rejects(
      r.use({ ...c, ...change }, async () => 0),
      /SESSION_EXPIRED|INVALID_LEASE/,
    );
  }
  t = 99;
  await r.use(c, async () => {
    t = 150;
    r.sweep();
    a.equal(r.items.size, 1);
  });
  t = 249;
  r.sweep();
  a.equal(r.items.size, 1);
  t = 250;
  await a.rejects(
    r.use(c, async () => 0),
    /SESSION_EXPIRED/,
  );
});
test("reject reentrant operations; cleanly release after failed task", async () => {
  const r = new Registry(10000);
  const c = r.acquire(defaults);
  await r.use(c, async () =>
    a.rejects(
      r.use(c, async () => 0),
      /SESSION_BUSY/,
    ),
  );
  await a.rejects(
    r.use(c, async () => {
      throw Error("test");
    }),
    /test/,
  );
  await r.use(c, async () => 0, true);
  a.equal(r.items.size, 0);
});
test("exclusive window group and foreground locks; different windows work", async () => {
  const l = new Locks();
  await l.run(["a", "foreground"], async () => {
    await a.rejects(
      l.run(["a"], async () => 0),
      /TARGET_BUSY/,
    );
    await a.rejects(
      l.run(["b", "foreground"], async () => 0),
      /TARGET_BUSY/,
    );
    await l.run(["b"], async () => 1);
  });
  a.equal(l.held.size, 0);
});
test("old credentials never carry across new managers", async () => {
  const r = new Registry(10000),
    old = r.acquire(defaults);
  const fresh = new Registry(10000);
  fresh.acquire(defaults);
  await a.rejects(
    fresh.use(old, async () => 0),
    /SESSION_EXPIRED/,
  );
});
test("caller owner priority and fail closed on missing configured identity", () => {
  const env = {
    CODEX_THREAD_ID: "thread-A",
    TCM_OWNER_ENV: "OTHER_ID",
    OTHER_ID: "other/对话:42",
    TCM_OWNER: "chosen",
  };
  a.equal(resolveOwner("manual", env), "manual");
  a.equal(resolveOwner(undefined, env), "chosen");
  a.equal(
    resolveOwner(undefined, { ...env, TCM_OWNER: undefined }),
    env.OTHER_ID,
  );
  a.equal(resolveOwner(undefined, { CODEX_THREAD_ID: "thread-A" }), "thread-A");
  a.throws(
    () =>
      resolveOwner(undefined, {
        TCM_OWNER_ENV: "ABSENT",
        CODEX_THREAD_ID: "fallback",
      }),
    /MISSING_OWNER_ENV/,
  );
  a.throws(() => resolveOwner("  ", env), /BAD_OWNER/);
  a.throws(
    () => readScope({ owner: "not-a-digest", context: "default" }),
    /BAD_OWNER/,
  );
  a.notEqual(ownerDigest("k", "A"), ownerDigest("k", "a"));
});
test("same context is unique only within its owner; a stolen ID does not change scope", async () => {
  const r = new Registry(15000);
  const a1 = r.acquire(defaults),
    b = r.acquire({ ...defaults, owner: "b".repeat(64) });
  a.throws(() => r.acquire(defaults), /CONTEXT_IN_USE/);
  a.equal(r.list().length, 2);
  a.deepEqual(
    r.list(a1.owner).map((x) => x.session),
    [a1.session],
  );
  a.equal("token" in r.list()[0], false);
  await a.rejects(
    r.use({ ...a1, owner: b.owner }, async () => 0),
    /SCOPE_MISMATCH/,
  );
  await a.rejects(
    r.use({ ...a1, context: "new" }, async () => 0),
    /SCOPE_MISMATCH/,
  );
  a.throws(() => r.releaseMany(a1.owner, [a1, b]), /SCOPE_MISMATCH/);
  a.equal(r.items.size, 2);
  a.deepEqual(r.releaseMany(a1.owner, [a1]), [a1.session]);
  a.equal(r.list()[0].session, b.session);
  r.acquire(defaults);
});
test("release-many rejects wrong proof or busy lease without partial release", async () => {
  const r = new Registry(15000);
  const one = r.acquire(defaults),
    two = r.acquire({ ...defaults, context: "another" });
  a.throws(
    () => r.releaseMany(one.owner, [one, { ...two, token: "wrong" }]),
    /INVALID_LEASE/,
  );
  await r.use(two, async () =>
    a.throws(() => r.releaseMany(one.owner, [one, two]), /SESSION_BUSY/),
  );
  a.equal(r.items.size, 2);
  a.deepEqual(r.releaseMany(one.owner, [one, two]), [one.session, two.session]);
  a.equal(r.items.size, 0);
});
test("different owners still contend on the same window", async () => {
  const locks = new Locks();
  await locks.run(
    ["window:w"],
    async () => {
      await a.rejects(
        locks.run(["window:w"], async () => 0, {
          owner: "b".repeat(64),
          context: "game",
        }),
        (e) => e instanceof Error && e.message === "TARGET_BUSY",
      );
    },
    defaults,
  );
});
