import type { Writable } from "node:stream";
import { Fault, assert } from "../core.ts";
import type { NativeSubmit } from "../wait.ts";
import { checkedRpc } from "./budget.ts";

// Only the locally bound NativeWindow supplies identity, coordinates and verb.
// Pipe frames are line-delimited, never parsed by a command interpreter.
const verbs = new Set([
  "minimize",
  "restore",
  "maximize",
  "close",
  "resize",
  "move-window",
]);
export class WindowChannel {
  private pending = new Map<number, (status: string) => void>();
  private next = 0;
  private pipe: Writable;
  private closed = false;
  constructor(pipe: Writable) {
    this.pipe = pipe;
  }
  receive(line: string) {
    const found = /^WINDOW (\d+) (SENT|GONE|DENIED|FAILED|EXPIRED)$/.exec(line);
    if (found) this.pending.get(Number(found[1]))?.(found[2]);
  }
  close() {
    this.closed = true;
    for (const finish of this.pending.values()) finish("UNKNOWN");
  }
  readonly submit: NativeSubmit = async (identity, verb, a, b, end) => {
    assert(verbs.has(verb), "UNSUPPORTED");
    const [hwnd, pid, created, tid, cls] = JSON.parse(identity);
    assert(
      [hwnd, pid, created, tid].every((value) => /^\d+$/.test(String(value))) &&
        typeof cls === "string" &&
        [a, b, end].every(Number.isSafeInteger),
      "WINDOW_IDENTITY_UNKNOWN",
    );
    assert(!this.closed && this.pipe.writable, "HIGH_EXITED");
    const id = ++this.next,
      ms = Math.min(3000, end - Date.now());
    assert(ms > 0, "TIMEOUT");
    const frame = [
      "WINDOW",
      id,
      verb,
      hwnd,
      pid,
      created,
      tid,
      Buffer.from(cls).toString("base64"),
      a,
      b,
      Date.now() + ms,
    ].join(" ");
    const send = checkedRpc(
      () =>
        new Promise((ok, fail) => {
          const finish = (result: string) => {
            if (!this.pending.delete(id)) return;
            clearTimeout(timer);
            if (result === "SENT") ok({});
            else
              fail(
                new Fault(
                  result === "GONE"
                    ? "TARGET_GONE"
                    : result === "DENIED"
                      ? "NATIVE_ACCESS_DENIED"
                      : result === "UNKNOWN"
                        ? "WINDOW_OUTCOME_UNKNOWN"
                        : result === "EXPIRED"
                          ? "TIMEOUT"
                          : "WINDOW_ACTION_FAILED",
                  {
                    backend: "win32",
                    action: verb,
                    dispatched: result === "UNKNOWN" ? null : false,
                  },
                ),
              );
          };
          const timer = setTimeout(() => finish("UNKNOWN"), ms);
          this.pending.set(id, finish);
          this.pipe.write(frame + "\n", (err) => {
            if (err) finish("UNKNOWN");
          });
        }),
    );
    await send("native/" + verb, {}, ms);
  };
}
