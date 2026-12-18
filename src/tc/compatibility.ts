import { Fault, assert, type Obj } from "../core.ts";

// The single inventory used by the adapters and the SDK compatibility check.
export const methods = {
  capabilities: "SystemService/GetCapabilities",
  list: "WindowsService/ListWindows",
  activate: "WindowsService/ActivateWindow",
  launch: "WindowsService/LaunchApp",
  screenshot: "ComputerService/Screenshot",
  keyboard: "ComputerService/Keyboard",
  pointer: "ComputerService/Pointer",
  tree: "AccessibilityService/GetTree",
  act: "AccessibilityService/Act",
} as const;
export const inventory: readonly string[] = Object.values(methods);
const required = [methods.capabilities, methods.list] as string[];
const features = ["windows", "a11y", "launch_app", "background_input"] as const;
export function inspectMethods(reported?: string[]) {
  const found =
    reported &&
    new Set(reported.map((m) => m.replace(/^\/?cua\.env\.v1\./, "")));
  const missing = found ? inventory.filter((m) => !found.has(m)) : null;
  const missingRequired = missing?.filter((m) => required.includes(m)) ?? [];
  if (missingRequired.length)
    throw new Fault("SDK_INCOMPATIBLE", { missingRequired });
  return {
    total: inventory.length,
    available: missing ? inventory.length - missing.length : null,
    missing,
  };
}
export function safeVersion(version: unknown) {
  return typeof version === "string" &&
    /^[0-9]+(?:\.[0-9]+){1,3}(?:[-+][\w.+-]{1,48})?$/.test(version)
    ? version
    : null;
}
function number(v: unknown) {
  return typeof v === "number" && Number.isSafeInteger(v) && v >= 0 ? v : null;
}
export function parseCapabilities(caps: Obj) {
  const version = safeVersion(caps.version);
  assert(version, "INVALID_CAPABILITIES");
  const protocolVersion = number(caps.protocolVersion),
    protocolRevision = number(caps.protocolRevision);
  if (protocolVersion !== null && protocolVersion !== 1)
    throw new Fault("PROTOCOL_INCOMPATIBLE", {
      expected: 1,
      protocolVersion,
      protocolRevision,
    });
  if (caps.protocolVersion !== undefined && protocolVersion === null)
    throw new Fault("INVALID_CAPABILITIES");
  const states = {} as Record<(typeof features)[number], boolean | null>;
  let inputPairs: false | null = null;
  for (const name of features) {
    const item = Array.isArray(caps.features)
      ? caps.features.find((x) => x?.name === name)
      : undefined;
    states[name] = item ? item.supported === true : null;
    // spacesd 0.19.1 reports this global input limitation under background_input.
    // Do not infer support from the absence of a limitation or expose arbitrary text.
    if (
      name === "background_input" &&
      typeof item?.limitation === "string" &&
      /^pointer\/key down-up pairs are not available(?:;|\.|$)/i.test(
        item.limitation.trim(),
      )
    )
      inputPairs = false;
  }
  if (states.windows === false)
    throw new Fault("BACKEND_INCOMPATIBLE", { feature: "windows" });
  return {
    version,
    protocolVersion,
    protocolRevision,
    features: states,
    inputPairs,
  };
}
export function compatibility(
  sdkVersion: string | null,
  rpc: ReturnType<typeof inspectMethods>,
  caps: ReturnType<typeof parseCapabilities>,
) {
  const {
    version: spacesdVersion,
    protocolVersion,
    protocolRevision,
    features,
  } = caps;
  const disabled = new Set(rpc.missing ?? []);
  if (features.a11y === false || disabled.has(methods.tree)) {
    disabled.add(methods.tree);
    disabled.add(methods.act);
  }
  if (features.launch_app === false) disabled.add(methods.launch);
  const status =
    disabled.size || features.background_input === false
      ? "degraded"
      : rpc.missing === null ||
          !sdkVersion ||
          protocolVersion === null ||
          protocolRevision === null ||
          Object.values(features).includes(null)
        ? "partial"
        : "ok";
  return {
    status,
    sdkVersion,
    spacesdVersion,
    protocolVersion,
    protocolRevision,
    rpc,
    features,
    inputPairs: caps.inputPairs,
    treeAvailable: disabled.has(methods.tree) ? false : features.a11y,
    disabled: [...disabled],
  };
}
export type Compatibility = ReturnType<typeof compatibility>;
