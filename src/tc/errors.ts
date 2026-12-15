import { createHmac, randomBytes } from "node:crypto";
import { Fault, type Obj } from "../core.ts";
import { methods, inventory } from "./compatibility.ts";

// Keyed per process. Even small user-controlled values cannot be guessed from a public hash.
const salt = randomBytes(32);
const categories = new Set([
  "InvalidArgument",
  "InvalidPlacement",
  "NotFound",
  "ProviderNotConfigured",
  "Unsupported",
  "SpacesdNotAvailable",
  "Timeout",
  "Runtime",
  "Env",
  "Http",
  "Unauthenticated",
  "PermissionDenied",
  "Transport",
  "DaemonNotRunning",
  "Closed",
  "CapabilityMissing",
  "HostCapabilityMissing",
  "TeleportRefused",
  "Internal",
  "AmbiguousSandbox",
  "InsufficientDisk",
  "ImageNotPublished",
  "Cancelled",
  "Cloud",
  "HostCapacity",
  "StaleSnapshot",
  "TargetGone",
  "InvalidResponse",
  "Unknown",
]);
function classify(e: unknown, message: string) {
  const tag = (e as { tag?: unknown } | null)?.tag;
  if (typeof tag === "string" && categories.has(tag)) return tag;
  if (
    e instanceof SyntaxError ||
    (e instanceof Fault && e.code === "EXPECTED_OBJECT")
  )
    return "InvalidResponse";
  if (/unsupported|not available through|unimplemented/i.test(message))
    return "Unsupported";
  if (/access denied|permission.?denied|E_ACCESSDENIED/i.test(message))
    return "PermissionDenied";
  if (/unauthenticated/i.test(message)) return "Unauthenticated";
  if (/invalid.?argument|invalid parameter/i.test(message))
    return "InvalidArgument";
  if (/deadline exceeded|timed? ?out/i.test(message)) return "Timeout";
  if (/connection refused|connection reset|transport error/i.test(message))
    return "Transport";
  return "Unknown";
}
export function rpcFault(
  method: string,
  error: unknown,
  elapsedMs: number,
  timedOut = false,
) {
  const message = String(error);
  let category = timedOut ? "Timeout" : classify(error, message);
  const generic = [
    "Unknown",
    "Env",
    "Runtime",
    "NotFound",
    "Internal",
  ].includes(category);
  if (!timedOut && generic) {
    if (
      method === methods.act &&
      /stale.?snapshot|snapshot.{0,50}(expired|current|exists)|expired snapshot|stale.?target/i.test(
        message,
      )
    )
      category = "StaleSnapshot";
    else if (/stale|window not found/i.test(message)) category = "TargetGone";
    else if (/unsupported|not available through/i.test(message))
      category = "Unsupported";
    else if (/access denied|permission.?denied|E_ACCESSDENIED/i.test(message))
      category = "PermissionDenied";
  }
  const code =
    category === "Timeout"
      ? "RPC_TIMEOUT"
      : category === "StaleSnapshot"
        ? "STALE_SNAPSHOT"
        : category === "TargetGone"
          ? "TARGET_GONE"
          : category === "PermissionDenied" &&
              (method === methods.tree || method === methods.act)
            ? "ACCESS_DENIED"
            : [
                  "Unsupported",
                  "CapabilityMissing",
                  "HostCapabilityMissing",
                ].includes(category)
              ? "UNSUPPORTED"
              : "RPC_FAILED";
  const fingerprint = createHmac("sha256", salt)
    .update(method + "\0" + category + "\0" + message)
    .digest("hex")
    .slice(0, 16);
  return new Fault(code, {
    method: inventory.includes(method) ? method : "unknown",
    category,
    elapsedMs: Math.max(0, Math.round(elapsedMs)),
    fingerprint,
  });
}
// A batch may have added step metadata. Never forward arbitrary fault details to audit.
export function auditRpc(e: unknown) {
  if (!(e instanceof Fault) || !e.details) return;
  const { method, category, elapsedMs, fingerprint } = e.details as Obj;
  if (
    typeof method === "string" &&
    inventory.includes(method) &&
    typeof category === "string" &&
    categories.has(category) &&
    Number.isSafeInteger(elapsedMs) &&
    typeof fingerprint === "string" &&
    /^[a-f0-9]{16}$/.test(fingerprint)
  )
    return { method, category, elapsedMs, fingerprint };
}
