import {
  localListener,
  type Listener,
  type ElevatedListener,
} from "./hotkey-listener.ts";
import { assert, Fault } from "../core.ts";
import type { OperationConfig } from "./stop.ts";
import { integrity, privileges, type ProcessLevel } from "../privilege.ts";
import type { NativeWindows } from "../wait.ts";

export function chord(text: string) {
  const keys = text
    .toUpperCase()
    .split("+")
    .map((k) => k.trim());
  const key = keys.pop()!;
  const modifiers: Record<string, number> = {
    CTRL: 2,
    ALT: 1,
    SHIFT: 4,
    WIN: 8,
  };
  let flags = 0;
  for (const label of keys) {
    const n = modifiers[label];
    assert(n && !(flags & n), "BAD_HOTKEY");
    flags |= n;
  }
  const functionKey = /^F(?:[1-9]|1\d|2[0-4])$/.test(key);
  const code = functionKey
    ? 111 + Number(key.slice(1))
    : /^[A-Z0-9]$/.test(key)
      ? key.charCodeAt(0)
      : key === "PAUSE"
        ? 19
        : key === "ESC"
          ? 27
          : 0;
  assert((flags || functionKey) && code && key !== "F12", "BAD_HOTKEY");
  return [String(code), String(flags)];
}
type Foreground = Pick<NativeWindows, "processLevel" | "foregroundPid">;

// This compares integrity at the time of a status query. Neither an installed
// hook nor a matching token proves the next physical shortcut will arrive.
export function hotkeyCoverage(
  hookReady: boolean,
  pid?: number,
  native?: Foreground,
) {
  let foreground: number | undefined;
  if (hookReady) {
    try {
      foreground = native?.foregroundPid?.() || undefined;
    } catch {
      /* A transient desktop change is not proof of elevation. */
    }
  }
  const access = hookReady
    ? privileges(native?.processLevel, pid, foreground)
    : undefined;
  const relation = access?.relation;
  const coverage = !hookReady
    ? "inactive"
    : relation === "lower"
      ? "insufficient"
      : relation === "equal" || relation === "higher"
        ? "compatible"
        : "unknown";
  return {
    hookReady,
    ready: coverage === "compatible",
    coverage,
    listenerLevel: access?.executor?.level ?? null,
    foregroundLevel: access?.target?.level ?? null,
    warning:
      coverage === "insufficient"
        ? "HOTKEY_FOREGROUND_HIGHER"
        : coverage === "unknown"
          ? "HOTKEY_COVERAGE_UNKNOWN"
          : undefined,
  };
}

export class Hotkey {
  private config: OperationConfig["emergencyStop"];
  private native?: Foreground;
  private local: Listener;
  private high?: ElevatedListener;
  // Remember failed attempts without keeping a retired controller and pipe alive.
  private tried = new WeakSet<ElevatedListener>();
  private args?: string[];
  private stop?: () => void;
  private report?: (code: string) => void;
  private closed = false;
  private current?: AbortController;
  private serial = Promise.resolve();
  private source?: "local" | "elevated";
  private pid?: number;
  private rid?: number;
  private error?: string;
  private fallback?: string;
  constructor(
    config: OperationConfig["emergencyStop"],
    native?: Foreground,
    local = localListener,
  ) {
    this.native = native;
    this.config = config;
    this.local = local;
  }
  async snapshot() {
    const initial = this.status();
    const generation = this.current;
    if (
      this.source !== "elevated" ||
      initial.coverage !== "unknown" ||
      !this.high
    )
      return initial;
    const level = await this.high.foreground().catch(() => undefined);
    return this.status(generation === this.current ? level : undefined);
  }
  status(sample?: ProcessLevel) {
    const { pid, rid, native } = this;
    const token =
      rid !== undefined && pid
        ? { pid, rid, level: integrity(rid) }
        : undefined;
    // A normal Manager may not be allowed to inspect the authenticated host.
    const coverage = hotkeyCoverage(
      !!pid,
      pid,
      token
        ? {
            foregroundPid: native?.foregroundPid,
            processLevel: (id) =>
              id === token.pid
                ? token
                : id === sample?.pid
                  ? sample
                  : (native?.processLevel?.(id) ?? {
                      pid: id,
                      level: "unknown",
                    }),
          }
        : native,
    );
    return {
      ...this.config,
      ignoreInjected: true,
      ...coverage,
      source: this.source ?? "inactive",
      switching: !!this.source && !pid && !this.error,
      fallback: this.fallback,
      error: this.error,
    };
  }
  start(stop: () => void, report: (code: string) => void) {
    if (!this.config.enabled || this.closed || this.args) return;
    this.stop = stop;
    this.report = report;
    try {
      this.args = [
        ...chord(this.config.hotkey),
        this.config.consume ? "1" : "0",
      ];
      this.select(this.local);
    } catch (e) {
      this.error = e instanceof Fault ? e.code : "HOTKEY_UNAVAILABLE";
      report(this.error);
    }
  }
  follow(host: ElevatedListener) {
    if (
      !this.args ||
      !this.config.followElevation ||
      this.closed ||
      this.tried.has(host)
    )
      return;
    this.tried.add(host);
    this.high = host;
    this.fallback = undefined;
    this.select(host.listen);
  }
  private select(listener: Listener) {
    this.current?.abort();
    const generation = (this.current = new AbortController());
    const elevated = listener !== this.local;
    this.source = elevated ? "elevated" : "local";
    this.pid = this.rid = this.error = undefined;
    // The previous instance must finish unhooking, even in pass-through mode.
    this.serial = this.serial.then(async () => {
      if (generation.signal.aborted) return;
      const timer = setTimeout(
        () => {
          if (generation.signal.aborted || generation !== this.current) return;
          this.error = "HOTKEY_TIMEOUT";
          generation.abort();
        },
        elevated ? 5000 : 20000,
      );
      const active = () =>
        !generation.signal.aborted && this.current === generation;
      let result: string;
      try {
        result = await listener(
          this.args!,
          generation.signal,
          (pid, rid) => {
            if (!active() || this.pid) return;
            clearTimeout(timer);
            this.pid = pid;
            this.rid = rid;
          },
          () => {
            if (active() && this.pid) this.stop?.();
          },
        );
      } catch (e) {
        result = e instanceof Fault ? e.code : "HOTKEY_UNAVAILABLE";
      } finally {
        clearTimeout(timer);
      }
      if (this.closed || this.current !== generation) return;
      generation.abort();
      this.pid = this.rid = this.source = undefined;
      const code = this.error ?? result;
      if (code !== "HOTKEY_HOST_CLOSED") this.report?.(code);
      if (elevated) {
        this.high = undefined;
        this.fallback = code === "HOTKEY_HOST_CLOSED" ? undefined : code;
        this.select(this.local);
      } else this.error = code;
    });
  }
  close() {
    this.closed = true;
    this.high = undefined;
    this.current?.abort();
    this.pid = this.rid = this.source = undefined;
  }
}
