import { unlink } from "node:fs/promises";
import { setTimeout as delay } from "node:timers/promises";

// Track only the unique paths allocated by this Manager. A Windows launcher and
// its elevated child can share the same image after the launcher has exited.
const pending = new Set<Promise<void>>();
const backoff = [40, 80, 160, 320, 640, 1000];
export function helperCleanup(
  path: string,
  report: (code: string) => void,
  remove: (file: string) => Promise<void> = unlink,
) {
  let done!: () => void;
  const finished = new Promise<void>((resolve) => {
    done = resolve;
  });
  pending.add(finished);
  let started = false;
  return () => {
    if (started) return;
    started = true;
    void (async () => {
      for (let attempt = 0; ; attempt++) {
        try {
          await remove(path);
          return;
        } catch (e) {
          const code = (e as NodeJS.ErrnoException)?.code;
          if (code === "ENOENT") return;
          const busy =
            code === "EBUSY" || code === "EPERM" || code === "EACCES";
          if (!busy || attempt === backoff.length) {
            report(busy ? code : "UNLINK_FAILED");
            return;
          }
          await delay(backoff[attempt]);
        }
      }
    })().finally(() => {
      pending.delete(finished);
      done();
    });
  };
}

export async function drainHelpers(timeout = 3000) {
  if (!pending.size) return true;
  const timer = new AbortController();
  try {
    return await Promise.race([
      Promise.all([...pending]).then(() => true),
      delay(timeout, false, { signal: timer.signal }),
    ]);
  } finally {
    timer.abort();
  }
}
