import { test } from "node:test";
import a from "node:assert/strict";
import { Lifecycle } from "../src/manager/lifecycle.ts";
import { ExecutionRouter } from "../src/execution/router.ts";
import { Backend } from "../src/backend.ts";
import { Fault, type Session } from "../src/core.ts";
import { setup, deferred } from "./fixture.ts";

const idle = {
  pinned: false,
  bound: false,
  pending: false,
  sessions: 0,
  gui: false,
};
test("idle actions preserve pinned managers, optional UI and unbound leases", () => {
  for (const action of ["auto", "standby", "exit", "keepAlive"] as const) {
    const policy = new Lifecycle(60, action);
    a.equal(policy.maintain(0, idle), undefined);
    a.equal(policy.maintain(59999, idle), undefined);
    const result = action === "keepAlive" ? undefined : "standby";
    a.equal(policy.maintain(60000, { ...idle, pinned: true }), result);
    a.equal(policy.maintain(60001, { ...idle, sessions: 1 }), result);
    a.equal(
      policy.maintain(60002, { ...idle, gui: true }),
      action === "exit" ? "exit" : result,
    );
    a.equal(
      policy.maintain(60003, idle),
      action === "auto" || action === "exit" ? "exit" : result,
    );
    a.equal(policy.maintain(60004, { ...idle, bound: true }), undefined);
    a.equal(policy.maintain(150000, { ...idle, pending: true }), undefined);
    a.equal(policy.maintain(150010, idle), undefined);
    policy.activity();
    a.equal(policy.maintain(220000, idle), undefined);
  }
});
function fixture() {
  const sessions = new Map<string, Session>();
  const attempts: {
    exit: () => void;
    backend: Backend;
    ready: () => void;
    fail: () => void;
  }[] = [];
  const router = new ExecutionRouter(
    sessions,
    undefined,
    (exit) => {
      const backend = new Backend(exit);
      const gate = deferred();
      backend.start = async () => gate.promise;
      attempts.push({
        exit,
        backend,
        ready: () => gate.resolve(),
        fail: () => gate.reject(new Fault("PORT_IN_USE")),
      });
      return backend;
    },
    () => {},
  );
  return {
    router,
    sessions,
    attempts,
    wake: () => router.wake(Date.now() + 5000),
  };
}
test("concurrent wake shares one result, failures stay visible until a successful retry", async () => {
  const { router, attempts, wake } = fixture();
  a.equal(router.status().state, "standby");
  const first = wake(),
    second = wake();
  a.equal(attempts.length, 1);
  a.equal(router.status().backend.state, "starting");
  attempts[0].fail();
  await Promise.all([first, second].map((p) => a.rejects(p, /PORT_IN_USE/)));
  a.equal(router.status().backend.lastError?.code, "PORT_IN_USE");
  a.equal(attempts[0].backend.closing, true);
  const next = wake();
  attempts[1].ready();
  a.equal(await next, await wake());
  a.equal(router.status().backend.lastError, undefined);
  router.close();
});
test("late executor exit cannot close its successor, stale sessions never replay input", async () => {
  const { router, attempts, wake, sessions } = fixture();
  const first = wake();
  attempts[0].ready();
  const original = await first;
  router.retire("IDLE_STANDBY");
  a.equal(router.status().state, "standby");
  const second = wake();
  attempts[1].ready();
  const next = await second;
  attempts[0].exit();
  a.equal(router.status().backend.instance, next.id);
  a.throws(() => router.check(original), /STALE_EXECUTOR/);
  const { s } = setup();
  s.executor = next.id;
  sessions.set(s.id, s);
  a.equal(router.selected(s), next);
  attempts[1].exit();
  a.equal(s.target, undefined);
  a.equal(sessions.size, 1);
  a.throws(() => router.selected(s), /NO_TARGET/);
  a.equal(router.status().backend.lastError?.code, "SPACESD_EXITED");
  router.close();
});
test("termination during startup does not publish a late generation", async () => {
  const { router, attempts, wake } = fixture();
  const p = wake();
  router.close();
  attempts[0].ready();
  await a.rejects(p, /STOPPING/);
  a.equal(router.status().backend.state, "stopped");
});
