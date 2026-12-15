import { sameBounds, type Win, type NativeWindow } from "./wait.ts";

// Read once, after identity verification. Only compare fields that both APIs report.
export function windowInfo(
  w: Win,
  handle: NativeWindow | undefined,
  diagnostic: boolean,
) {
  const n = handle?.verify(w) ? handle.read() : undefined;
  const result = n
    ? {
        ...w,
        focused: n.focused,
        state: n.state,
        pointerInside: n.pointerInside,
        onScreen: n.onScreen && w.onScreen,
      }
    : { ...w, pointerInside: null };
  if (!diagnostic) return result;
  const sources = {
    id: "tc",
    epoch: "tc",
    pid: "tc",
    app: "tc",
    title: "tc",
    bounds: "tc",
    display: "tc",
    z: "tc",
    focused: n ? "win32" : "tc",
    state: n ? "win32" : "tc",
    pointerInside: n ? "win32" : "unknown",
    onScreen: n ? "both" : "tc",
  };
  const differences: Record<string, unknown> = {};
  if (n)
    for (const key of ["focused", "state", "onScreen", "bounds"] as const) {
      const equal =
        key === "bounds" ? sameBounds(w.bounds, n.bounds) : w[key] === n[key];
      if (!equal)
        differences[key] = { tc: w[key], win32: n[key], used: sources[key] };
    }
  return {
    ...result,
    diagnostic: {
      native: n ? "verified" : handle ? "unverified" : "unavailable",
      sources,
      differences,
    },
  };
}
