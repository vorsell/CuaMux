import { createHmac, randomUUID } from "node:crypto";
import { assert, str, type Obj } from "./core.ts";

const fallback = "node:" + randomUUID();

export function resolveOwner(
  explicit?: string,
  env: NodeJS.ProcessEnv = process.env,
) {
  let value = explicit ?? env.TCM_OWNER;
  if (value === undefined) {
    if (env.TCM_OWNER_ENV !== undefined) {
      const name = env.TCM_OWNER_ENV;
      assert(/^[A-Za-z_][A-Za-z0-9_]*$/.test(name), "BAD_OWNER_ENV");
      value = env[name];
      assert(value !== undefined && value.trim().length, "MISSING_OWNER_ENV");
    } else {
      value = env.CODEX_THREAD_ID ?? fallback;
    }
  }
  assert(
    value.trim().length &&
      value.length <= 512 &&
      !/[\u0000-\u001f\u007f]/.test(value),
    "BAD_OWNER",
  );
  return value;
}

export function ownerDigest(key: string, owner: string) {
  return createHmac("sha256", key)
    .update("owner:v1:" + owner)
    .digest("hex");
}

// Resolve identity in the caller, never from the environment of the first server process.
export function readScope(q: Obj) {
  const owner = str(q.owner, 64);
  const context = str(q.context, 100);
  assert(/^[0-9a-f]{64}$/.test(owner), "BAD_OWNER");
  assert(/^[a-zA-Z0-9_-]{1,100}$/.test(context), "BAD_CONTEXT");
  return { owner, context };
}
