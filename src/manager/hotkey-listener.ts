import { createInterface } from "node:readline";
import type { ProcessLevel } from "../privilege.ts";
import { companion } from "./companion.ts";

// Only lifecycle, token identity and a single stop signal cross this boundary.
export type Listener = (
  args: string[],
  signal: AbortSignal,
  ready: (pid: number, rid?: number) => void,
  stop: () => void,
) => Promise<string>;

export type ElevatedListener = {
  listen: Listener;
  foreground: () => Promise<ProcessLevel | undefined>;
};

export const localListener: Listener = async (args, signal, ready, stop) => {
  const child = await companion("StopHotkey", args);
  return new Promise((done) => {
    let result = "HOTKEY_EXITED";
    const finish = () => child.stdin.end();
    const ended = () => {
      signal.removeEventListener("abort", finish);
      done(result);
    };
    child.once("error", ended);
    // Wait for exit, not just an acknowledgement, before handing over the hook.
    child.once("close", ended);
    createInterface({ input: child.stdout }).on("line", (line) => {
      if (line === "READY" && child.pid) ready(child.pid);
      if (line === "STOP") stop();
      if (line === "CONFLICT" || line === "UNAVAILABLE")
        result = "HOTKEY_" + line;
    });
    if (signal.aborted) finish();
    else signal.addEventListener("abort", finish, { once: true });
  });
};
