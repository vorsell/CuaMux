import { assert, obj, type Obj, type Target } from "../core.ts";

export type Rpc = (method: string, args: Obj, timeout: number) => Promise<Obj>;
export type PreparedInput = (rpc: Rpc, timeout: number) => Promise<Obj>;
export const windowRef = ({ id, epoch }: Target) => ({ id, epoch });
export const delivery = (foreground: boolean) =>
  foreground ? "DELIVERY_FOREGROUND" : "DELIVERY_BACKGROUND";

// Decode only after release bookkeeping: a bad report must not cause a second key-up.
export function receipt(result: Obj, foreground: boolean, element: boolean) {
  const report = obj(result.report);
  if (!foreground)
    assert(
      report.delivery === delivery(false) &&
        !report.focusChanged &&
        !report.pointerMoved,
      "BACKGROUND_VIOLATION",
    );
  if (!element) return report;
  if (foreground)
    assert(report.delivery === delivery(true), "DELIVERY_UNCONFIRMED");
  return {
    delivery: report.delivery,
    focusChanged: !!report.focusChanged,
    pointerMoved: !!report.pointerMoved,
  };
}
