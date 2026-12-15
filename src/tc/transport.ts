import { pathToFileURL } from "node:url";
import { Fault, obj } from "../core.ts";
import { delivery, type Rpc } from "./types.ts";
import {
  compatibility,
  inspectMethods,
  methods,
  parseCapabilities,
  safeVersion,
} from "./compatibility.ts";
import { rpcFault } from "./errors.ts";
type Client = {
  callJson: (
    method: string,
    json: string,
    user: undefined,
    opts: { signal: AbortSignal },
  ) => Promise<string>;
  jsonMethods?: () => string[];
  hasFeature?: (
    feature: string,
    opts: { signal: AbortSignal },
  ) => Promise<boolean>;
};
export function transport(client: Client): Rpc {
  return async (method, args, ms) => {
    const started = performance.now(),
      ctl = new AbortController();
    let timer: NodeJS.Timeout | undefined;
    try {
      const result = await Promise.race([
        client.callJson(method, JSON.stringify(args), undefined, {
          signal: ctl.signal,
        }),
        new Promise<never>((_, reject) => {
          timer = setTimeout(() => {
            reject(new Fault("RPC_TIMEOUT"));
            ctl.abort();
          }, ms);
        }),
      ]);
      return obj(JSON.parse(result));
    } catch (e) {
      throw rpcFault(
        method,
        e,
        performance.now() - started,
        ctl.signal.aborted,
      );
    } finally {
      clearTimeout(timer);
    }
  };
}
export async function capabilities(rpc: Rpc, ms = 1500) {
  return parseCapabilities(await rpc(methods.capabilities, {}, ms));
}
export async function inspectClient(
  client: Client,
  version: unknown,
  remaining: () => number,
) {
  if (typeof client.callJson !== "function")
    throw new Fault("SDK_INCOMPATIBLE", { api: "callJson" });
  let reported: string[] | undefined;
  try {
    reported = client.jsonMethods?.();
  } catch {
    /* No usable inventory. */
  }
  if (!Array.isArray(reported) || !reported.every((m) => typeof m === "string"))
    reported = undefined;
  const rpc = inspectMethods(reported);
  const send = transport(client);
  const caps = await capabilities(send, Math.min(remaining(), 1500));
  // Use the negotiated feature list first. Only query a11y separately when absent.
  if (caps.features.a11y === null && client.hasFeature) {
    const ms = Math.min(remaining(), 500);
    try {
      const signal = AbortSignal.timeout(ms);
      const available = await Promise.race([
        client.hasFeature("a11y", { signal }),
        new Promise<null>((resolve) =>
          signal.addEventListener("abort", () => resolve(null), { once: true }),
        ),
      ]);
      if (typeof available === "boolean") caps.features.a11y = available;
    } catch {
      /* unknown */
    }
  }
  const info = compatibility(safeVersion(version), rpc, caps);
  const checked: Rpc = async (method, args, ms) => {
    const background =
      info.features.background_input === false &&
      (args.delivery === delivery(false) ||
        (args.target as { delivery?: unknown } | undefined)?.delivery ===
          delivery(false));
    if (background || info.disabled.includes(method))
      throw new Fault("UNSUPPORTED", {
        ...(rpcFault(method, { tag: "CapabilityMissing" }, 0)
          .details as object),
        rpcDispatched: false,
      });
    return send(method, args, ms);
  };
  return { info, rpc: checked };
}

export async function connector(path: string, address: string, token: string) {
  const sdk = await import(pathToFileURL(path).href);
  if (typeof sdk.embedded !== "function")
    throw new Fault("SDK_INCOMPATIBLE", { api: "embedded" });
  const embedded = sdk.embedded(),
    version =
      typeof sdk.cuaSdkVersion === "function" ? sdk.cuaSdkVersion() : null;
  if (typeof embedded.spacesd !== "function")
    throw new Fault("SDK_INCOMPATIBLE", { api: "spacesd" });
  return async (remaining: () => number, connected: () => void) => {
    let client: Client;
    try {
      client = await embedded.spacesd("http://" + address, token, {
        signal: AbortSignal.timeout(Math.min(800, remaining())),
      });
    } catch (e) {
      const tag = (e as { tag?: unknown })?.tag;
      if (
        tag === "Unauthenticated" ||
        tag === "PermissionDenied" ||
        tag === "InvalidArgument"
      )
        throw new Fault("SPACESD_CONNECT_FAILED", { category: tag });
      throw new Fault("SPACESD_CONNECT_PENDING");
    }
    connected();
    return inspectClient(client, version, remaining);
  };
}
