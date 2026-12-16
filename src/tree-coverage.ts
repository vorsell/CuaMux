import type { Tree } from "./tree.ts";
import { interactive } from "./tree-search.ts";

// Classify the raw tree before folding. A title-bar subtree stays searchable:
// custom controls in that region are not necessarily system buttons.
export function coverage(tree: Tree) {
  const nodeCount = tree.nodes.length;
  let titleBarNodes = 0,
    contentNodes = 0,
    interactiveContentNodes = 0;
  let titleEnd = 0;
  for (const n of tree.nodes) {
    if (/^title_?bar$/i.test(n.role)) titleEnd = Math.max(titleEnd, n.end);
    if (n.index < titleEnd) {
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
