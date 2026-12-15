import { Worker } from "node:worker_threads";
import { assert, Fault, str, type Obj } from "./core.ts";
import type { Tree, Node } from "./tree.ts";
import type { SearchJob, TextJob } from "./regex-worker.ts";
export type RegexOptions = { maxRegexLength: number; regexTimeoutMs: number };
const flags = (q: Obj) => (q.caseSensitive ? "u" : "iu");
export function validateSearch(q: Obj, limit = 4096) {
  for (const key of ["regex", "caseSensitive"])
    if (q[key] !== undefined)
      assert(
        q.action === "find" && typeof q[key] === "boolean",
        "BAD_SEARCH_FLAG",
      );
  if (!q.regex) return;
  assert(
    !q.exact && (q.name !== undefined || q.value !== undefined),
    "BAD_REGEX_OPTIONS",
  );
  for (const v of [q.name, q.value])
    if (v !== undefined) {
      const pattern = str(v, 4096);
      assert(pattern.length <= limit, "REGEX_TOO_LONG");
      // Compile syntax only. Never execute caller patterns on the Manager thread.
      try {
        new RegExp(pattern, flags(q));
      } catch {
        throw new Fault("INVALID_REGEX");
      }
    }
}
export function interactive(n: Node) {
  return (
    n.actions.length > 0 ||
    n.states.includes("editable") ||
    /^(button|check_?box|radio_?button|edit|text_?field|link|hyperlink|menu_?item|combo_?box|slider|tab(_?item)?|tree_?item|list_?item|switch|toggle_?button)$/i.test(
      n.role,
    )
  );
}

export function matcher(q: Obj) {
  const normalize = (v: string) => (q.caseSensitive ? v : v.toLowerCase());
  const match = (v: unknown) => {
    if (v === undefined || q.regex) return () => true;
    const expected = normalize(str(v, 4096));
    return (s: string) =>
      q.exact ? normalize(s) === expected : normalize(s).includes(expected);
  };
  const name = match(q.name),
    value = match(q.value),
    role = String(q.role ?? "").toLowerCase();
  const states =
    q.state === undefined
      ? []
      : [q.state].flat().map((s) => str(s).toLowerCase());
  return (n: Node) =>
    (!role || role === n.role.toLowerCase()) &&
    name(n.name) &&
    value(n.value) &&
    (!q.interactive || interactive(n)) &&
    states.every((s) => n.states.some((v) => v.toLowerCase() === s));
}

let worker: Worker | undefined;
let tail = Promise.resolve();
function execute(job: SearchJob | TextJob, ms: number) {
  const ext = import.meta.url.endsWith(".ts") ? "ts" : "js";
  const w = (worker ??= new Worker(
    new URL("./regex-worker." + ext, import.meta.url),
    { env: {} },
  ));
  return new Promise<number[]>((resolve, reject) => {
    const cleanup = () => {
      clearTimeout(timer);
      w.off("message", success);
      w.off("error", fail);
      w.off("exit", fail);
      w.unref();
    };
    const cancel = (code: string) => {
      cleanup();
      worker = undefined;
      w.on("error", () => {});
      void w.terminate();
      reject(new Fault(code));
    };
    const fail = () => cancel("REGEX_WORKER_FAILED");
    const success = (indices: number[]) => {
      cleanup();
      resolve(indices);
    };
    const timer = setTimeout(() => cancel("REGEX_TIMEOUT"), ms);
    w.ref();
    w.once("message", success);
    w.once("error", fail);
    w.once("exit", fail);
    try {
      w.postMessage(job);
    } catch {
      fail();
    }
  });
}
function schedule<T>(task: () => Promise<T>) {
  const work = tail.then(task);
  tail = work.then(
    () => {},
    () => {},
  );
  return work;
}
export function textHits(job: TextJob, timeout: number, end: number) {
  return schedule(() => {
    const ms = Math.min(timeout, end - Date.now());
    assert(ms > 0, "TIMEOUT");
    return execute(job, ms);
  });
}
export async function regexHits(
  tree: Tree,
  q: Obj,
  timeout: number,
  end: number,
) {
  const root = q.node === undefined ? undefined : tree.byId.get(String(q.node));
  assert(q.node === undefined || root, "ELEMENT_NOT_FOUND");
  return schedule(async () => {
    const eligible = matcher(q),
      rows: SearchJob["rows"] = [];
    for (let i = root?.index ?? 0; i < (root?.end ?? tree.nodes.length); i++) {
      const n = tree.nodes[i];
      if (eligible(n))
        rows.push([i, q.name ? n.name : "", q.value ? n.value : ""]);
    }
    const ms = Math.min(timeout, end - Date.now());
    assert(ms > 0, "TIMEOUT");
    const indices = await execute(
      {
        flags: flags(q),
        name: q.name as string | undefined,
        value: q.value as string | undefined,
        rows,
      },
      ms,
    );
    return indices.map((i) => tree.nodes[i]);
  });
}
