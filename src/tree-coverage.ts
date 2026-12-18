import type { Tree, Node } from "./tree.ts";
import { interactive } from "./tree-search.ts";

// Some providers flatten the non-client area. Require structural or
// geometric evidence before discounting a detached, otherwise normal button.
function detachedCaption(tree: Tree) {
  const bar = tree.nodes.find((n) => /^title_?bar$/i.test(n.role));
  const box =
    bar?.bounds ??
    tree.windowBounds ??
    tree.roots.find((n) => /^window$/i.test(n.role))?.bounds;
  const captions = new Set<Node>();
  const candidates: Node[] = [];
  for (const n of tree.nodes) {
    if (n.parentId && !/^window$/i.test(tree.byId.get(n.parentId)?.role ?? ""))
      continue;
    if (n.children.length || n.value || n.states.includes("editable")) continue;
    if (n.caption) {
      captions.add(n);
      continue;
    }
    const b = n.bounds;
    if (!box || !b || n.role !== "button") continue;
    const top = b.y - box.y,
      right = box.x + box.width - b.x - b.width;
    if (
      top >= -4 &&
      top <= Math.min(12, box.height * 0.1) &&
      b.height <= Math.min(80, bar ? box.height + 8 : box.height * 0.18) &&
      right >= -4 &&
      right <= Math.min(240, box.width * 0.4) &&
      b.width <= 120
    )
      candidates.push(n);
  }
  // A contiguous row anchored at the right edge is stronger evidence than
  // a button count, a translated label or a single button near the toolbar.
  candidates.sort((a, b) => b.bounds!.x - a.bounds!.x);
  const strip: Node[] = [];
  if (box) {
    let edge = box.x + box.width;
    for (const n of candidates) {
      const b = n.bounds!,
        first = strip[0]?.bounds;
      if (Math.abs(edge - b.x - b.width) > (first ? 3 : 10)) continue;
      if (
        first &&
        (Math.abs(b.y - first.y) > 3 || Math.abs(b.height - first.height) > 3)
      )
        continue;
      strip.push(n);
      edge = b.x;
    }
  }
  if (strip.length > 1 || bar) for (const n of strip) captions.add(n);
  return captions;
}

// Classify the raw tree before folding. A title-bar subtree stays searchable:
// custom controls in that region are not necessarily system buttons.
export function coverage(tree: Tree) {
  const nodeCount = tree.nodes.length;
  let titleBarNodes = 0,
    contentNodes = 0,
    interactiveContentNodes = 0;
  const detached = detachedCaption(tree);
  let titleEnd = 0;
  for (const n of tree.nodes) {
    if (/^title_?bar$/i.test(n.role)) titleEnd = Math.max(titleEnd, n.end);
    if (n.index < titleEnd || detached.has(n)) {
      titleBarNodes++;
      continue;
    }
    const container = /^(window|pane|group|custom|container|generic)$/i.test(
      n.role,
    );
    const action = interactive(n) && !/^window$/i.test(n.role);
    if (action || (!container && (n.name || n.value || n.description))) {
      contentNodes++;
      if (action) interactiveContentNodes++;
    }
  }
  return {
    status: !nodeCount ? "empty" : contentNodes ? "available" : "limited",
    coverage: !nodeCount
      ? "none"
      : interactiveContentNodes
        ? "interactive"
        : contentNodes
          ? "content"
          : titleBarNodes
            ? "window"
            : "unknown",
    nodeCount,
    titleBarNodes,
    contentNodes,
    interactiveContentNodes,
    sourceTruncated: tree.sourceTruncated,
  };
}
