import { assert, obj, type Obj } from "./core.ts";
import { readScope } from "./scope.ts";
import type { Results } from "./results.ts";

// Only public result data enters the cache. Never serialize a request, lease or screenshot.
const publicActions = new Set([
  "windows",
  "history",
  "sessions",
  "run",
  "info",
  "target",
  "wait-window",
  "wait-focus",
  "wait-pointer-inside",
  "status",
  "launch",
  "focus",
  "move-window",
  "resize",
  "restore",
  "maximize",
  "minimize",
]);
export function validateOutput(q: Obj) {
  if (q.output !== undefined) {
    assert(
      publicActions.has(String(q.action)) &&
        (q.output === "auto" || q.output === "paged"),
      "BAD_OUTPUT_MODE",
    );
    assert(!q.summary, "BAD_OUTPUT_MODE");
  }
  if (q.action === "run" && q.summary !== undefined)
    assert(typeof q.summary === "boolean", "BAD_SUMMARY");
}
function line(row: unknown) {
  return JSON.stringify(row, (k, v) =>
    /^(image|token|lease|credentials|password|secret|authorization)$/i.test(k)
      ? undefined
      : v,
  );
}
function compact(action: string, data: unknown) {
  if (!Array.isArray(data)) return line(data);
  if (action !== "windows") return data.map(line).join("\n");
  return data
    .map((row) => {
      const w = obj(row);
      return [
        w.focused ? "*" : "-",
        "[" + w.id + "]",
        w.pid,
        w.app,
        String(w.state).replace(/^WINDOW_STATE_/, ""),
        ...(w.privilege
          ? [
              "[" +
                String(
                  (w.privilege as { target?: Obj }).target?.level ?? "unknown",
                ) +
                "]",
            ]
          : []),
        w.title,
      ]
        .join(" ")
        .replace(/\p{Cc}/gu, " ");
    })
    .join("\n");
}
export function present(
  results: Results,
  q: Obj,
  data: unknown,
  scope?: import("./results.ts").ResultScope,
) {
  if (q.output === undefined) return { data };
  validateOutput(q);
  const action = String(q.action);
  const text = compact(action, data);
  const view = results.save(
    scope ?? readScope(q),
    action,
    text,
    q.output === "paged",
  );
  if (q.output === "paged") return { data: view };
  // Preserve pipeline objects even when the default PowerShell view shows one page.
  return { data, view: view ?? (action === "windows" ? { text } : undefined) };
}
