import { Fault, assert, type Obj } from "./core.ts";
import { auditRpc } from "./tc/errors.ts";

export class Startup {
  readonly started = Date.now();
  readonly deadline: number;
  stage = "verify";
  attempts = 0;
  last?: Fault;
  constructor(seconds: number, requested?: number) {
    const local = this.started + seconds * 1000;
    assert(
      requested === undefined || Number.isSafeInteger(requested),
      "BAD_START_DEADLINE",
    );
    this.deadline = Math.min(requested ?? local, local);
  }
  remaining = () => {
    const ms = this.deadline - Date.now();
    assert(ms > 0, "START_TIMEOUT");
    return ms;
  };
  async wait<T>(stage: string, run: () => Promise<T>): Promise<T> {
    this.stage = stage;
    const ms = this.remaining();
    let timer: NodeJS.Timeout | undefined;
    try {
      const result = await Promise.race([
        run(),
        new Promise<never>((_, reject) => {
          timer = setTimeout(() => reject(new Fault("START_TIMEOUT")), ms);
        }),
      ]);
      this.remaining();
      return result;
    } finally {
      clearTimeout(timer);
    }
  }
  details(error?: unknown) {
    const failure =
      error instanceof Fault && error.code !== "START_TIMEOUT"
        ? error
        : this.last;
    const detail = failure?.details as Obj | undefined;
    // Only fixed compatibility fields and the sanitized RPC summary cross IPC.
    const reason =
      failure &&
      [
        "SDK_INCOMPATIBLE",
        "PROTOCOL_INCOMPATIBLE",
        "BACKEND_INCOMPATIBLE",
        "SPACESD_CONNECT_FAILED",
      ].includes(failure.code)
        ? detail
        : undefined;
    return {
      stage: this.stage,
      attempts: this.attempts,
      elapsedMs: Date.now() - this.started,
      lastCode: failure?.code,
      rpc: auditRpc(failure),
      reason,
    };
  }
}
