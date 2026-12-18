import { AsyncLocalStorage } from "node:async_hooks";
import { assert, Fault, type Obj } from "../core.ts";
import { methods } from "../tc/compatibility.ts";
import type { Rpc } from "../tc/types.ts";
import type { Capability } from "../manager/requests.ts";
import { isInput } from "../input.ts";
import { treeActions } from "../tree.ts";

type Step = { a: string; q: Obj };
type Operation = { budget: Budget; action: string; charged: boolean };
const current = new AsyncLocalStorage<Operation>();
function capability(a: string): Capability {
  return isInput(a)
    ? "input"
    : [
          "focus",
          "close",
          "maximize",
          "minimize",
          "move-window",
          "resize",
          "restore",
        ].includes(a)
      ? "window"
      : "read";
}
function internalList(a: string) {
  return (
    capability(a) !== "read" ||
    treeActions.includes(a) ||
    ["shot", "focus", "wait-stable", "wait-change"].includes(a)
  );
}

// Each bound session has one lease. Registry.use serializes work on it.
// Internal identity checks and retry attempts are never separate operations.
export class Budget {
  readonly cancel = new AbortController();
  readonly abilities: Capability[];
  readonly expires?: number;
  readonly limit?: number;
  used = 0;
  private touch: () => void;
  constructor(
    abilities: Capability[],
    touch: () => void,
    limit?: number,
    seconds?: number,
  ) {
    this.abilities = abilities;
    this.touch = touch;
    this.limit = limit;
    if (seconds) this.expires = Date.now() + seconds * 1000;
  }
  get expired() {
    return this.expires !== undefined && Date.now() >= this.expires;
  }
  check() {
    assert(!this.cancel.signal.aborted, "ELEVATION_REVOKED");
    assert(!this.expired, "ELEVATION_EXPIRED");
  }
  preflight(steps: Step[], capture: (q: Obj) => boolean) {
    this.check();
    let cost = 0,
      dirty = false;
    for (const { a, q } of steps) {
      const ability = capability(a);
      assert(this.abilities.includes(ability), "ABILITY_DENIED");

      // A write can invalidate a cached tree needed by a later step.
      if (ability !== "read") dirty = true;
      const recapture =
        dirty &&
        q.snapshotId === undefined &&
        q.node === undefined &&
        ["tree", "find"].includes(a) &&
        !Number(q.offset);
      if (
        a !== "wait" &&
        a !== "snapshot" &&
        (!treeActions.includes(a) || recapture || capture(q))
      )
        cost++;
      if (q.shot && a !== "shot") cost++;
    }
    if (this.limit !== undefined && this.used + cost > this.limit)
      throw new Fault("OPERATION_LIMIT", {
        needed: cost,
        remaining: this.limit - this.used,
        dispatched: false,
      });
  }
  operation(action: string) {
    const op: Operation = { action, budget: this, charged: false };
    return <T>(run: () => Promise<T>) => {
      this.check();
      return current.run(op, run);
    };
  }
  before(op: Operation, method: string) {
    this.check();
    if (op.charged || (method === methods.list && internalList(op.action)))
      return false;
    assert(
      this.limit === undefined || this.used < this.limit,
      "OPERATION_LIMIT",
    );
    this.used++;
    op.charged = true;
    this.touch();
    return true;
  }
}
export function checkedRpc(rpc: Rpc): Rpc {
  return async (method, args, timeout) => {
    const op = current.getStore();
    if (!op) return rpc(method, args, timeout);
    let charged = false;
    try {
      charged = op.budget.before(op, method);
    } catch (e) {
      throw new Fault(e instanceof Fault ? e.code : "ELEVATION_REVOKED", {
        rpcDispatched: false,
        dispatched: false,
      });
    }
    try {
      return await rpc(method, args, timeout);
    } catch (e) {
      if (
        charged &&
        e instanceof Fault &&
        (e.details as Obj | undefined)?.rpcDispatched === false
      ) {
        op.budget.used--;
        op.charged = false;
      }
      throw e;
    }
  };
}
// Always allow the paired release of a key or mouse button already sent.
export function cleanup<T>(run: () => T) {
  return current.exit(run);
}
