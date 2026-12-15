import { strict as a } from "node:assert";
import fs from "node:fs";
import { basename } from "node:path";
import { createAudit } from "../src/audit.ts";
import { syncBuiltinESMExports } from "node:module";
import net from "node:net";
import { Duplex } from "node:stream";
import { test } from "node:test";
import { audit, cfg } from "../src/backend.ts";
import { ManagerClient } from "../src/client.ts";

test("only pipe connect denials report an undispatched request", async (t) => {
  let failure: Error;
  t.mock.method(fs, "readFileSync", () => "0".repeat(64));
  t.mock.method(net, "connect", () =>
    Object.assign(
      new Duplex({
        read() {
          this.destroy(failure);
        },
        write(_chunk, _encoding, callback) {
          callback();
        },
      }),
      { setTimeout() {} },
    ),
  );
  syncBuiltinESMExports();
  try {
    const client = new ManagerClient(".", { owner: "test" });
    for (const code of ["EACCES", "EPERM"]) {
      failure = Object.assign(new Error(), { syscall: "connect", code });
      await a.rejects(client.request({ action: "status" }), {
        code: "IPC_ACCESS_DENIED",
        details: {
          stage: "connect",
          dispatched: false,
          action: "status",
          hint: "Check caller sandbox restrictions and named pipe permissions. Verify access with cu status.",
        },
      });
    }
    for (const [syscall, code] of [
      ["connect", "ETIMEDOUT"],
      ["write", "EACCES"],
      ["read", "ECONNRESET"],
    ]) {
      failure = Object.assign(new Error(), { syscall, code });
      await a.rejects(
        client.request({ action: "status" }),
        (e) => e === failure,
      );
    }
  } finally {
    t.mock.restoreAll();
    syncBuiltinESMExports();
  }
});

test("audit disk errors are specific, nonfatal and omit row data", (t) => {
  let code = "ENOSPC";
  const logging = cfg.logging;
  const log = t.mock.method(console, "error", () => {});
  t.mock.method(fs, "mkdirSync", () => {
    throw Object.assign(new Error(), { code });
  });
  syncBuiltinESMExports();
  try {
    cfg.logging = true;
    audit({ private: "hidden" });
    code = "EACCES";
    audit({ private: "hidden" });
    const [full, other] = log.mock.calls.map((call) => call.arguments);
    a.match(full[0], /DISK_FULL/);
    a.equal(full[1].stage, "audit");
    a.doesNotMatch(JSON.stringify(full), /hidden/);
    a.deepEqual(other, ["AUDIT_WRITE_FAILED"]);
  } finally {
    cfg.logging = logging;
    t.mock.restoreAll();
    syncBuiltinESMExports();
  }
});

test("audit history and rotation are scoped to the configured logs", (t) => {
  const { history, audit } = createAudit(
    { logging: true, logDays: 30, logMiB: 1 },
    "fixture",
  );
  const active = "manager-2026-01-02.jsonl";
  const old = "manager-2026-01-01.jsonl";
  const names = [
    old,
    "spacesd-2026-01-01.jsonl",
    active,
    "manager-notes.jsonl",
  ];
  const now = Date.now();
  t.mock.method(fs, "mkdirSync", () => {});
  t.mock.method(fs, "readdirSync", () =>
    names.map((name) => ({ name, isFile: () => true })),
  );
  t.mock.method(fs, "statSync", (path: string) => ({
    size: 128,
    mtimeMs: basename(path) === active ? now : now - 31 * 86400000,
  }));
  t.mock.method(fs, "readFileSync", (path: string) =>
    [
      { owner: "a", session: "s", file: basename(path) },
      { owner: "b", session: "s" },
      { owner: "a", session: "other" },
    ]
      .map((row) => JSON.stringify(row))
      .join("\n"),
  );
  const removed: string[] = [];
  t.mock.method(fs, "unlinkSync", (path: string) =>
    removed.push(basename(path)),
  );
  const append = t.mock.method(fs, "appendFileSync", () => {});
  syncBuiltinESMExports();
  try {
    a.deepEqual(history(1, "s", "a"), [
      { owner: "a", session: "s", file: active },
    ]);
    audit({ action: "test" });
    a.deepEqual(removed, [old]);
    a.equal(append.mock.callCount(), 1);
  } finally {
    t.mock.restoreAll();
    syncBuiltinESMExports();
  }
});
