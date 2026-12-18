import { methods } from "./compatibility.ts";
import {
  assert,
  int,
  obj,
  str,
  type Target,
  type Rect,
  type Obj,
} from "../core.ts";
import { windowRef, delivery, type Rpc, type PreparedInput } from "./types.ts";
export const treeMethod = methods.tree;
export const actMethod = methods.act;

const text = (v: unknown) => (typeof v === "string" ? v : "");
const strings = (v: unknown) =>
  Array.isArray(v) ? v.filter((x): x is string => typeof x === "string") : [];
const id = (v: unknown) => str(typeof v === "number" ? String(int(v)) : v, 128);
function rectangle(value: unknown): Rect | undefined {
  if (!value) return;
  const r = obj(value);
  // Proto JSON omits zero-valued coordinates. A missing size is not a usable box.
  const { x = 0, y = 0, width, height } = r;
  if (
    typeof x !== "number" ||
    typeof y !== "number" ||
    typeof width !== "number" ||
    typeof height !== "number" ||
    ![x, y, width, height].every(Number.isFinite) ||
    width <= 0 ||
    height <= 0
  )
    return;
  return { x, y, width, height };
}
// Retain only a boolean hint, never expose raw accessibility attributes.
function captionRole(role: string, nativeRole: string, attrs: Obj) {
  if (!/^(button|menu_?item)$/i.test(role)) return false;
  const names = [
    nativeRole,
    text(attrs.automationId),
    text(attrs.AutomationId),
    text(attrs.automation_id),
  ];
  return names.some((id) =>
    /^(?:system|window|caption|titlebar)?(?:minimize|maximize|restore|close|systemmenu)(?:button)?$/i.test(
      id,
    ),
  );
}
function decodeNode(value: unknown) {
  const r = obj(value);
  const states = strings(r.states),
    role = text(r.role),
    nativeRole = text(r.nativeRole);
  const secret =
    /password|protected/i.test([role, nativeRole, ...states].join(" ")) ||
    String(obj(r.attributes ?? {}).isPassword).toLowerCase() === "true";
  return {
    id: id(r.elementId),
    parentId:
      r.parentId === undefined || r.parentId === ""
        ? undefined
        : id(r.parentId),
    rawDepth: int(r.depth ?? 0, 0, 256),
    states,
    role,
    nativeRole,
    caption: captionRole(role, nativeRole, obj(r.attributes ?? {})),
    name: text(r.name),
    value: secret ? "" : text(r.value),
    description: secret ? "" : text(r.description),
    actions: strings(r.actions),
    bounds: rectangle(r.bounds),
  };
}
export type Snapshot = ReturnType<typeof decodeSnapshot>;
export function decodeSnapshot(r: Obj, limit: number) {
  const rows = r.nodes ?? [];
  assert(Array.isArray(rows) && rows.length <= limit, "BAD_TREE");
  return {
    snapshotId: str(r.snapshotId),
    nodes: rows.map(decodeNode),
    sourceTruncated:
      r.truncated === true || rows.length >= limit
        ? true
        : r.truncated === false
          ? false
          : null,
  };
}
export async function getTree(
  rpc: Rpc,
  t: Target,
  limits: { maxDepth: number; maxNodes: number; maxBytes: number },
  ms: number,
) {
  const { maxDepth, maxNodes, maxBytes } = limits;
  const r = await rpc(
    treeMethod,
    { window: windowRef(t), maxDepth, maxNodes, includeHidden: false },
    ms,
  );
  const w = obj(r.window);
  assert(w.id === t.id && String(w.epoch ?? 0) === t.epoch, "TARGET_GONE");
  const bytes =
    JSON.stringify(r).length * 2 +
    (Array.isArray(r.nodes) ? r.nodes.length * 1024 : 0);
  assert(bytes <= maxBytes, "TREE_TOO_LARGE");
  return { snapshot: decodeSnapshot(r, maxNodes), bytes };
}
export function elementInput(
  snapshotId: string,
  elementId: string,
  foreground: boolean,
  operation: { kind: "click" } | { kind: "set"; value: string },
): PreparedInput {
  const args = {
    element: { snapshotId, elementId },
    delivery: delivery(foreground),
    ...(operation.kind === "set"
      ? { action: "ACCESSIBILITY_ACTION_SET_VALUE", value: operation.value }
      : { action: "ACCESSIBILITY_ACTION_PRESS" }),
  };
  return (rpc, ms) => rpc(actMethod, args, ms);
}
