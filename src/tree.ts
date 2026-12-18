import { probeMode } from "./probe-manager.ts";
import { assert, int, str, type Obj, type Rect } from "./core.ts";
import { boundsSpace, type Projection } from "./geometry.ts";
import { interactive, matcher, validateSearch } from "./tree-search.ts";
import type { Snapshot } from "./tc/accessibility.ts";

export type TreeOptions = {
  maxDepth: number;
  maxNodes: number;
  maxChildren: number;
  maxTextLength: number;
  maxOutputChars: number;
  collapseAnonymous: boolean;
};
export type Node = Snapshot["nodes"][number] & {
  children: Node[];
  depth: number;
  end: number;
  index: number;
};
export type Tree = ReturnType<typeof indexTree>;

const identifier = (v: unknown) =>
  str(typeof v === "number" ? String(int(v)) : v, 128);
const fields = ["name", "value", "description"] as const;

// Preserve raw relationships independently of folding, text previews and search.
export function indexTree(
  { snapshotId, nodes: rows, sourceTruncated }: Snapshot,
  windowBounds?: Rect,
) {
  const byId = new Map<string, Node>(),
    roots: Node[] = [],
    nodes: Node[] = [],
    stack: Node[] = [];
  for (const row of rows) {
    const { id, parentId, rawDepth } = row;
    assert(!byId.has(id), "BAD_TREE");
    while (stack.length && stack.at(-1)!.rawDepth >= rawDepth) stack.pop();
    // Sparse UIA output can jump from a caption button at depth 5 to a
    // full-window document at depth 8. Never infer that the button owns it.
    if (parentId === undefined && row.role === "document") {
      const previous = stack.at(-1);
      if (
        previous?.role === "button" &&
        previous.bounds &&
        row.bounds &&
        row.bounds.width > previous.bounds.width &&
        row.bounds.height > previous.bounds.height
      )
        stack.pop();
    }
    const parent = parentId === undefined ? stack.at(-1) : byId.get(parentId);
    assert(parentId === undefined || parent, "BAD_TREE_PARENT");
    const n: Node = {
      ...row,
      parentId: parent?.id,
      depth: parent ? parent.depth + 1 : 0,
      children: [],
      index: nodes.length,
      end: nodes.length + 1,
    };
    assert(n.depth <= 256, "BAD_TREE");
    byId.set(id, n);
    nodes.push(n);
    (parent?.children ?? roots).push(n);
    stack.push(n);
  }
  for (let i = nodes.length - 1; i >= 0; i--) {
    const n = nodes[i];
    if (n.parentId) {
      const parent = byId.get(n.parentId)!;
      parent.end = Math.max(parent.end, n.end);
    }
  }
  // Search slices are valid only if descendants form a contiguous preorder range.
  for (const n of nodes) {
    let next = n.index + 1;
    for (const child of n.children) {
      assert(child.index === next, "BAD_TREE_PARENT");
      next = child.end;
    }
  }
  return {
    snapshotId,
    byId,
    roots,
    nodes,
    sourceTruncated,
    ...(windowBounds ? { windowBounds } : {}),
  };
}

export const treeActions = ["tree", "find", "element", "snapshot", "diff"];
export function validateTree(q: Obj, regexLimit?: number) {
  validateSearch(q, regexLimit);
  const action = q.action;
  probeMode(q);
  if (q.from !== undefined || q.summary !== undefined)
    assert(action === "diff", "BAD_DIFF_OPTIONS");
  if (q.drop !== undefined || q.clear !== undefined)
    assert(action === "snapshot", "BAD_SNAPSHOT_OPTIONS");
  if (action === "snapshot") {
    if (q.drop !== undefined) str(q.drop);
    if (q.clear !== undefined)
      assert(typeof q.clear === "boolean" && !q.drop, "BAD_SNAPSHOT_OPTIONS");
    for (const key of [
      "snapshotId",
      "node",
      "offset",
      "refresh",
      "count",
      "bounds",
      "space",
      "frame",
    ])
      assert(q[key] === undefined, "BAD_SNAPSHOT_OPTIONS");
    return;
  }
  if (action === "diff") {
    if (q.from !== undefined) str(q.from);
    if (q.summary !== undefined)
      assert(typeof q.summary === "boolean", "BAD_DIFF_OPTIONS");
    assert(
      q.refresh === undefined && q.frame === undefined && q.space === undefined,
      "BAD_DIFF_OPTIONS",
    );
    if (q.snapshotId !== undefined)
      assert(q.from !== undefined && q.from !== q.snapshotId, "BAD_DIFF_PAIR");
    if (Number(q.offset) > 0)
      assert(
        q.snapshotId !== undefined && q.from !== undefined,
        "DIFF_PAIR_REQUIRED",
      );
  }
  if (!treeActions.includes(String(action))) return;
  boundsSpace(q);
  for (const key of ["refresh", "raw", "interactive", "exact", "path", "text"])
    if (q[key] !== undefined) assert(typeof q[key] === "boolean", "BAD_FLAG");
  if (q.snapshotId !== undefined) {
    str(q.snapshotId);
    assert(!q.refresh, "SNAPSHOT_CONFLICT");
  }
  if (q.node !== undefined) identifier(q.node);
  if (action === "element") identifier(q.id);
  if (q.offset !== undefined) int(q.offset, 0, 100000000);
  if (q.count !== undefined) int(q.count, 1, 100000);
  if (q.depth !== undefined) int(q.depth, 0, 256);
  for (const key of ["maxNodes", "maxChildren"])
    if (q[key] !== undefined) int(q[key], 1, 5000);
  if (action === "find") {
    for (const k of ["name", "role", "value"])
      if (q[k] !== undefined) str(q[k], 4096);
    if (q.state !== undefined) for (const v of [q.state].flat()) str(v);
  }
  if (q.field !== undefined)
    assert(q.text && fields.some((f) => f === q.field), "BAD_TEXT_FIELD");
}
function lookup(t: Tree, v: unknown) {
  const n = t.byId.get(identifier(v));
  assert(n, "ELEMENT_NOT_FOUND");
  return n;
}
function foldable(n: Node): boolean {
  return (
    n.children.length === 1 &&
    !n.name &&
    !n.value &&
    !n.description &&
    !n.states.some((s) => s !== "enabled") &&
    !interactive(n) &&
    /^(group|pane|custom|container|generic)$/i.test(n.role)
  );
}
function collapse(n: Node) {
  while (foldable(n)) n = n.children[0];
  return n;
}
export function preview(
  n: Node,
  t: Tree,
  c: TreeOptions,
  projection?: Projection,
  path = false,
) {
  const row: Obj = {
    id: n.id,
    parentId: n.parentId,
    role: n.role,
    rawDepth: n.rawDepth,
    children: n.children.length,
  };
  if (projection) row.bounds = n.bounds ? projection.map(n.bounds) : null;
  if (n.states.length) row.states = n.states;
  for (const k of fields)
    if (n[k]) {
      const v = n[k];
      if (v.length > c.maxTextLength) {
        const chars = Array.from(v);
        row[k] =
          chars.length > c.maxTextLength
            ? chars.slice(0, c.maxTextLength).join("") + "…"
            : v;
        if (chars.length > c.maxTextLength) row[k + "Length"] = chars.length;
      } else row[k] = v;
    }
  if (path) {
    const ids = [n.id];
    while (n.parentId) {
      n = t.byId.get(n.parentId)!;
      ids.push(n.id);
    }
    row.path = ids.reverse();
  }
  return row;
}

type Resume = {
  node?: string;
  offset: number;
  remaining: number;
  reason: string;
};
const size = (v: unknown) => JSON.stringify(v).length;
export function renderTree(
  t: Tree,
  q: Obj,
  c: TreeOptions,
  projection?: Projection,
  regexResults?: Node[],
) {
  validateTree(q);
  const offset = int(q.offset ?? 0, 0, 100000000);
  const base = {
    snapshotId: t.snapshotId,
    sourceTruncated: t.sourceTruncated,
    captured: t.nodes.length,
    ...(projection
      ? { space: projection.space, frameId: projection.frameId }
      : {}),
  };
  const budget = c.maxOutputChars;
  const checked = (result: Obj) => {
    assert(size(result) <= budget, "TREE_OUTPUT_TOO_SMALL");
    return result;
  };
  if (q.action === "element") {
    const n = lookup(t, q.id);
    const element = {
      ...preview(n, t, c, projection, !!q.path),
      nativeRole: n.nativeRole,
      actions: n.actions,
    };
    if (!q.text)
      return checked({
        ...base,
        element,
        outputTruncated: fields.some((k) => k + "Length" in element),
      });
    const field = (q.field ??
      (n.value
        ? "value"
        : n.name
          ? "name"
          : "description")) as (typeof fields)[number];
    const chars = Array.from(n[field]);
    let count = int(q.count ?? 500, 1, 100000);
    for (;;) {
      const text = chars.slice(offset, offset + count).join("");
      const more = offset + count < chars.length;
      const page = {
        ...base,
        element,
        field,
        text,
        offset,
        length: chars.length,
        nextOffset: more ? offset + count : undefined,
        outputTruncated: more,
      };
      if (size(page) <= budget) return page;
      assert(count > 1, "TREE_OUTPUT_TOO_SMALL");
      count = Math.floor(count / 2);
    }
  }
  const root = q.node === undefined ? undefined : lookup(t, q.node);
  const nodes: Obj[] = [],
    continuations: Resume[] = [];
  const max = int(q.maxNodes ?? c.maxNodes, 1, 5000);
  const count = int(
    q.count ?? (q.action === "find" ? max : (q.maxChildren ?? c.maxChildren)),
    1,
    100000,
  );
  const output = { ...base, nodes, continuations, outputTruncated: false };
  // Account for each compact JSON row and reserve space for all active ancestors' resume points.
  let left = budget - size(output) - 128;
  const add = (row: Obj) => {
    const cost = size(row) + 1;
    if (nodes.length >= max || left < cost) return false;
    nodes.push(row);
    left -= cost;
    return true;
  };
  if (q.action === "find") {
    assert(!q.regex || regexResults, "REGEX_WORKER_REQUIRED");
    const hits =
      regexResults ??
      (root ? t.nodes.slice(root.index, root.end) : t.nodes).filter(matcher(q));
    let i = offset;
    for (; i < hits.length && i - offset < count; i++)
      if (!add(preview(hits[i], t, c, projection, !!q.path))) break;
    assert(i !== offset || offset >= hits.length, "TREE_OUTPUT_TOO_SMALL");
    const more = i < hits.length;
    return checked({
      ...output,
      matches: hits.length,
      offset,
      outputTruncated:
        more || nodes.some((row) => fields.some((k) => k + "Length" in row)),
      nextOffset: more ? i : undefined,
      searchComplete: t.sourceTruncated === false,
    });
  }
  const depth = int(q.depth ?? c.maxDepth, 0, 256),
    width = int(q.maxChildren ?? c.maxChildren, 1, 5000);
  let rootDepth = 0;
  for (
    let p = root?.parentId ? t.byId.get(root.parentId) : undefined;
    p;
    p = p.parentId ? t.byId.get(p.parentId) : undefined
  ) {
    if (q.raw || !c.collapseAnonymous || !foldable(p)) rootDepth++;
  }
  const visit = (n: Node, relativeDepth: number, displayParent?: string) => {
    const row = preview(n, t, c, projection);
    return add({
      ...row,
      displayParent,
      relativeDepth,
      displayDepth: relativeDepth + rootDepth,
    });
  };
  const walk = (parent: Node | undefined, level: number, first: boolean) => {
    const list = parent?.children ?? t.roots;
    let i = first ? offset : 0;
    if (i >= list.length) return;
    const limit = Math.min(
      list.length,
      i + (first ? Math.min(count, width) : width),
    );
    const resume: Resume = {
      node: parent?.id,
      offset: i,
      remaining: list.length - i,
      reason: "children",
    };
    const cost = size(resume) + 16;
    left -= cost;
    if (level > depth) resume.reason = "depth";
    else
      for (; i < limit; i++) {
        const n = q.raw || !c.collapseAnonymous ? list[i] : collapse(list[i]);
        const needs = n.children.length
          ? size({
              node: n.id,
              offset: 0,
              remaining: n.children.length,
              reason: "children",
            }) + 16
          : 0;
        left -= needs;
        const ok = visit(n, level, parent?.id);
        left += needs;
        if (!ok) {
          resume.reason = nodes.length >= max ? "nodes" : "chars";
          break;
        }
        walk(n, level + 1, false);
      }
    if (i < list.length)
      continuations.push({ ...resume, offset: i, remaining: list.length - i });
    else left += cost;
  };
  if (root) assert(visit(root, 0), "TREE_OUTPUT_TOO_SMALL");
  walk(root, root ? 1 : 0, true);
  assert(nodes.length || !continuations.length, "TREE_OUTPUT_TOO_SMALL");
  output.outputTruncated =
    continuations.length > 0 ||
    nodes.some((row) => fields.some((k) => k + "Length" in row));
  return checked(output);
}
