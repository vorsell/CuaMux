import { test } from "node:test";
import assert from "node:assert/strict";
import { drainHelpers, helperCleanup } from "../src/helper-files.ts";

test("shutdown waits for helper exit and retries only transient Windows sharing errors", async () => {
  const paths: string[] = [],
    failures: string[] = [];
  const codes = ["EBUSY", "EACCES", "EPERM"];
  const clean = helperCleanup(
    "owned.exe",
    (c) => failures.push(c),
    async (path) => {
      paths.push(path);
      if (codes.length)
        throw Object.assign(new Error("locked"), { code: codes.shift() });
    },
  );
  assert.equal(await drainHelpers(5), false);
  const drained = drainHelpers();
  clean();
  clean();
  assert.equal(await drained, true);
  assert.deepEqual(paths, Array(4).fill("owned.exe"));
  assert.deepEqual(failures, []);
});

test("missing helpers are harmless and permanent failures do not leak the path", async () => {
  const failures: string[] = [];
  for (const code of ["ENOENT", "EIO"]) {
    const clean = helperCleanup(
      "private-name.exe",
      (c) => failures.push(c),
      async () => {
        throw Object.assign(new Error("private-name.exe"), { code });
      },
    );
    clean();
  }
  assert.equal(await drainHelpers(), true);
  assert.deepEqual(failures, ["UNLINK_FAILED"]);
});
