import { assert, type Obj } from "./core.ts";
import { preview, type Tree, type TreeOptions } from "./tree.ts";
import { compareTrees, type Change } from "./tree-diff.ts";
export function renderDiff(old: Tree, fresh: Tree, q: Obj, c: TreeOptions) {
  const { summary, changes } = compareTrees(old, fresh, q);
  const base = {
    fromSnapshotId: old.snapshotId,
    snapshotId: fresh.snapshotId,
    summary,
    beforeSourceTruncated: old.sourceTruncated,
    afterSourceTruncated: fresh.sourceTruncated,
    comparisonComplete:
      old.sourceTruncated === false &&
      fresh.sourceTruncated === false &&
      !summary.ambiguous,
    total: changes.length,
  };
  if (q.summary) return { ...base, outputTruncated: false };
  const offset = Number(q.offset ?? 0),
    count = Math.min(Number(q.count ?? c.maxNodes), c.maxNodes);
  let clipped = false;
  const compact = (v: unknown) => {
    if (typeof v !== "string" || v.length <= c.maxTextLength) return v;
    clipped = true;
    return Array.from(v).slice(0, c.maxTextLength).join("") + "…";
  };
  const format = ({ type, before, after, fields, reason }: Change) => {
    const node = after ?? before!;
    const row: Obj = {
      type,
      oldId: before?.id,
      id: after?.id,
      role: node.role,
      name: compact(node.name),
      reason,
    };
    if (reason === "coverage") row.candidate = before ? "removed" : "added";
    if (q.path) {
      if (before) row.oldPath = preview(before, old, c, undefined, true).path;
      if (after) row.path = preview(after, fresh, c, undefined, true).path;
    }
    if (fields)
      row.fields = Object.fromEntries(
        Object.entries(fields).map(([k, v]) => [
          k,
          { before: compact(v.before), after: compact(v.after) },
        ]),
      );
    else {
      if (node.value) row.value = compact(node.value);
      if (node.description) row.description = compact(node.description);
      if (node.states.length) row.states = node.states;
      if (q.bounds) row.bounds = node.bounds ?? null;
    }
    return row;
  };
  const rows: Obj[] = [];
  let left = c.maxOutputChars - JSON.stringify(base).length - 128;
  for (let i = offset; i < changes.length && rows.length < count; i++) {
    const row = format(changes[i]);
    left -= JSON.stringify(row).length + 1;
    if (left < 0) break;
    rows.push(row);
  }
  const next = offset + rows.length,
    more = next < changes.length;
  assert(rows.length || !more, "TREE_OUTPUT_TOO_SMALL");
  const output = {
    ...base,
    changes: rows,
    offset,
    nextOffset: more ? next : undefined,
    outputTruncated: more || clipped,
  };
  assert(
    JSON.stringify(output).length <= c.maxOutputChars,
    "TREE_OUTPUT_TOO_SMALL",
  );
  return output;
}
