export type ProcessLevel = {
  pid: number;
  level:
    | "untrusted"
    | "low"
    | "medium"
    | "high"
    | "system"
    | "protected"
    | "unknown";
  rid?: number;
  created?: string;
  reason?: string;
  failedAt?: string;
};
export type ProcessReader = (pid: number) => ProcessLevel;

export function integrity(rid: number): ProcessLevel["level"] {
  return rid >= 0x5000
    ? "protected"
    : rid >= 0x4000
      ? "system"
      : rid >= 0x3000
        ? "high"
        : rid >= 0x2000
          ? "medium"
          : rid >= 0x1000
            ? "low"
            : "untrusted";
}

// Compare the actual token levels. A failed lookup is never evidence of elevation.
export function privileges(
  read?: ProcessReader,
  executorPid?: number,
  targetPid?: number,
  diagnostic = false,
) {
  const inspect = (pid: number) => {
    let p: ProcessLevel;
    try {
      p = read?.(pid) ?? {
        pid,
        level: "unknown",
        reason: "native_unavailable",
      };
    } catch {
      p = { pid, level: "unknown", reason: "query_failed" };
    }
    return p;
  };
  const manager = inspect(process.pid),
    executor = executorPid ? inspect(executorPid) : null,
    target = targetPid !== undefined ? inspect(targetPid) : null;
  const describe = (p: ProcessLevel | null) =>
    p &&
    (diagnostic
      ? p
      : {
          pid: p.pid,
          level: p.level,
          ...(p.reason ? { reason: p.reason } : {}),
        });
  const a = executor?.rid,
    b = target?.rid;
  return {
    manager: describe(manager),
    executor: describe(executor),
    target: describe(target),
    relation:
      a === undefined || b === undefined
        ? "unknown"
        : a < b
          ? "lower"
          : a > b
            ? "higher"
            : "equal",
  };
}
