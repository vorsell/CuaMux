import { test } from "node:test";
import a from "node:assert/strict";
import { Startup } from "../src/startup.ts";
import { processOptions } from "../src/tc/process.ts";
import { methods } from "../src/tc/compatibility.ts";
import { rpcFault } from "../src/tc/errors.ts";
import { Fault } from "../src/core.ts";
test("shared startup deadline limits even a non-cooperative SDK and preserves the last stage", async () => {
  const deadline = Date.now() + 40,
    startup = new Startup(14, deadline);
  a.equal(startup.deadline, deadline);
  startup.attempts = 3;
  startup.last = rpcFault(methods.capabilities, new Error("private"), 2);
  await a.rejects(
    startup.wait("compatibility", async () => new Promise(() => {})),
    /START_TIMEOUT/,
  );
  const details = startup.details(new Fault("START_TIMEOUT"));
  a.equal(details.stage, "compatibility");
  a.equal(details.attempts, 3);
  a.equal(details.rpc?.method, methods.capabilities);
  a.equal(details.lastCode, "RPC_FAILED");
  a.doesNotMatch(JSON.stringify(details), /private/);
});
test("requested deadline cannot extend local budget or start work after expiry", async () => {
  const startup = new Startup(2, Date.now() + 50000);
  a.equal(startup.deadline, startup.started + 2000);
  let ran = false;
  await a.rejects(
    new Startup(2, 1).wait("sdk", async () => {
      ran = true;
    }),
    /START_TIMEOUT/,
  );
  a.equal(ran, false);
  a.throws(() => new Startup(2, NaN), /BAD_START_DEADLINE/);
});
test("TC process options isolate inherited CUA settings and child credentials", () => {
  const parent = {
    PATH: "kept",
    CuA_ENV_TOKEN: "old",
    CUA_HOME: "old",
    CUA_OPTION: "old",
  };
  const opts = processOptions(
    "127.0.0.1:3211",
    "logs",
    "runtime",
    "private",
    parent,
  );
  a.equal(opts.env.CUA_ENV_TOKEN, "private");
  a.equal((opts.env as NodeJS.ProcessEnv).PATH, "kept");
  a.doesNotMatch(JSON.stringify([opts.args, opts.sdkEnv]), /old|private/);
  a.doesNotMatch(JSON.stringify(opts.env), /old/);
  a.equal(parent.CuA_ENV_TOKEN, "old");
  a.ok(opts.args.includes("--no-access-log"));
  a.ok(opts.args.includes("127.0.0.1:3211"));
});
