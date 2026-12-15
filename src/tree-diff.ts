import { assert, type Obj } from "./core.ts";
import type { Tree, Node } from "./tree.ts";
type Kind = "added" | "removed" | "changed" | "ambiguous";
export type Change = {
  type: Kind;
  before?: Node;
  after?: Node;
  fields?: Record<string, { before: unknown; after: unknown }>;
  reason?: string;
};
function unique(nodes: Node[], key: (n: Node) => string) {
  const map = new Map<string, Node | null>();
  for (const n of nodes) {
    const k = key(n);
    if (k) map.set(k, map.has(k) ? null : n);
  }
  return map;
}
const identity = (n: Node) => (n.name ? JSON.stringify([n.role, n.name]) : "");
const rectangle = (n: Node) =>
  n.bounds ? JSON.stringify([n.role, n.bounds]) : "";
const sorted = (xs: string[]) => [...new Set(xs)].sort();
const parent = (t: Tree, n: Node) =>
  n.parentId === undefined ? undefined : t.byId.get(n.parentId);
function pairTrees(old: Tree, fresh: Tree) {
  const pairs = new Map<Node, Node>(),
    reverse = new Map<Node, Node>(),
    uncertain = new Set<Node>();
  const groups: [Node[], Node[]][] = [[old.roots, fresh.roots]];
  const link = (a: Node, b: Node) => {
    pairs.set(a, b);
    reverse.set(b, a);
    if (a.children.length || b.children.length)
      groups.push([a.children, b.children]);
  };
  const anchorOld = unique(old.nodes, identity),
    anchorNew = unique(fresh.nodes, identity);
  // Globally unique named elements can move between two matched parents.
  for (const [key, a] of anchorOld) {
    const b = anchorNew.get(key);
    if (a && b) link(a, b);
  }
  for (const [left, right] of groups) {
    const match = (
      key: (n: Node) => string,
      allow: (a: Node, b: Node) => boolean = () => true,
    ) => {
      const l = unique(
        left.filter((n) => !pairs.has(n)),
        key,
      );
      const r = unique(
        right.filter((n) => !reverse.has(n)),
        key,
      );
      for (const [k, a] of l) {
        const b = r.get(k);
        if (a && b && allow(a, b)) link(a, b);
      }
    };
    match(identity);
    match((n) => n.name);
    // Geometry is only supporting evidence, never use ids as cross-capture keys.
    match(rectangle, (a, b) => a.name === b.name);
    // Ignore matched siblings that moved to a different parent when comparing positions.
    const oldGroup = new Set(left),
      newGroup = new Set(right);
    const oldLocal = left.filter(
      (n) => !pairs.has(n) || newGroup.has(pairs.get(n)!),
    );
    const newLocal = right.filter(
      (n) => !reverse.has(n) || oldGroup.has(reverse.get(n)!),
    );
    const positions = new Map(newLocal.map((n, i) => [n, i]));
    const indices = new Map(oldLocal.map((n, i) => [n, i]));
    const neighbors = (a: Node, b: Node) => {
      const i = indices.get(a)!,
        j = positions.get(b)!;
      const prev =
        i > 0 && j > 0 && pairs.get(oldLocal[i - 1]) === newLocal[j - 1];
      const next =
        i + 1 < oldLocal.length &&
        j + 1 < newLocal.length &&
        pairs.get(oldLocal[i + 1]) === newLocal[j + 1];
      return {
        adjacent: prev || next,
        aligned: oldLocal.length === newLocal.length && i === j,
      };
    };
    // A renamed sibling can coexist with removals of the same role. Require an
    // independent matched neighbor, in addition to a unique identical rectangle.
    match(rectangle, (a, b) => neighbors(a, b).adjacent);
    match(
      (n) => n.role || "<anonymous>",
      (a, b) => {
        const { adjacent, aligned } = neighbors(a, b);
        return (
          (a.name === b.name || a.children.length === b.children.length) &&
          (adjacent || aligned)
        );
      },
    );
    const l = left.filter((n) => !pairs.has(n)),
      r = right.filter((n) => !reverse.has(n));
    for (const [side, other] of [
      [l, r],
      [r, l],
    ]) {
      const roles = new Set(other.map((n) => n.role));
      for (const n of side) if (roles.has(n.role)) uncertain.add(n);
    }
  }
  for (const tree of [old, fresh])
    for (const n of tree.nodes) {
      const p = parent(tree, n);
      if (p && uncertain.has(p)) uncertain.add(n);
    }
  return { pairs, reverse, uncertain };
}
function fieldChanges(
  old: Tree,
  fresh: Tree,
  a: Node,
  b: Node,
  pairs: Map<Node, Node>,
  bounds: boolean,
) {
  const fields: NonNullable<Change["fields"]> = {};
  for (const k of [
    "role",
    "nativeRole",
    "name",
    "description",
    "value",
    "states",
    "actions",
    "bounds",
  ] as const) {
    if (k === "bounds" && !bounds) continue;
    const x = a[k] ?? null,
      y = b[k] ?? null;
    const before = Array.isArray(x) ? sorted(x) : x,
      after = Array.isArray(y) ? sorted(y) : y;
    if (JSON.stringify(before) !== JSON.stringify(after))
      fields[k] = { before, after };
  }
  const p = parent(old, a),
    q = parent(fresh, b);
  if (p ? !q || pairs.get(p) !== q : !!q)
    fields.parentId = { before: a.parentId ?? null, after: b.parentId ?? null };
  return fields;
}
export function compareTrees(old: Tree, fresh: Tree, opts: Obj) {
  const { pairs, reverse, uncertain } = pairTrees(old, fresh);
  const root =
    opts.node === undefined ? undefined : old.byId.get(String(opts.node));
  assert(opts.node === undefined || root, "ELEMENT_NOT_FOUND");
  const newRoot = root ? pairs.get(root) : undefined;
  const changes: Change[] = [];
  const unmatched = (node: Node, before: boolean) => {
    const cause = uncertain.has(node)
      ? "identity"
      : (before ? fresh : old).sourceTruncated !== false
        ? "coverage"
        : undefined;
    changes.push({
      type: cause ? "ambiguous" : before ? "removed" : "added",
      reason: cause,
      ...(before ? { before: node } : { after: node }),
    });
  };
  const inside = (n: Node, r?: Node) =>
    !!r && n.index >= r.index && n.index < r.end;
  for (const a of old.nodes) {
    const b = pairs.get(a);
    if (root && !inside(a, root) && !(b && inside(b, newRoot))) continue;
    if (!b) {
      unmatched(a, true);
      continue;
    }
    const ap = parent(old, a),
      bp = parent(fresh, b);
    const fields = fieldChanges(old, fresh, a, b, pairs, !!opts.bounds);
    if (
      fields.parentId &&
      ((ap && !pairs.has(ap)) || (bp && !reverse.has(bp)))
    ) {
      changes.push({
        type: "ambiguous",
        before: a,
        after: b,
        reason: "parent",
      });
      continue;
    }
    if (Object.keys(fields).length)
      changes.push({ type: "changed", before: a, after: b, fields });
  }
  for (const b of fresh.nodes)
    if (!reverse.has(b) && (!root || inside(b, newRoot))) unmatched(b, false);
  const summary = { added: 0, removed: 0, changed: 0, ambiguous: 0 };
  for (const change of changes) summary[change.type]++;
  return { changes, summary };
}
