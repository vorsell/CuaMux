import { execFile, spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { promisify } from "node:util";
import { helperCleanup } from "../helper-files.ts";
import { join } from "node:path";
import { Fault } from "../core.ts";
import { audit, root, runtime } from "../backend.ts";

// Helpers have no SDK access, caller credentials or network listener.
// Their inherited pipes also carry the Manager lifetime.
export async function companion(kind: "Panel" | "StopHotkey", args: string[]) {
  const folder = join(
    process.env.SystemRoot!,
    "Microsoft.NET",
    "Framework64",
    "v4.0.30319",
  );
  const out = join(runtime, "TCM-" + kind + "-" + randomUUID() + ".exe");
  const refs = [
    "System",
    "System.Core",
    "System.Windows.Forms",
    "System.Drawing",
  ];
  const sources =
    kind === "Panel"
      ? [
          "Panel",
          "Accessibility",
          "Views",
          "Sessions",
          "Permissions",
          "Settings",
        ].map((n) => join(root, "gui", n + ".cs"))
      : ["StopChord", "StopHotkey"].map((n) => join(root, "native", n + ".cs"));
  if (kind === "Panel")
    refs.push(
      "System.Web.Extensions",
      "WPF/UIAutomationTypes",
      "WPF/UIAutomationProvider",
      "WPF/WindowsBase",
    );
  const env: NodeJS.ProcessEnv = {};
  for (const name of [
    "SystemRoot",
    "WINDIR",
    "TEMP",
    "TMP",
    "USERPROFILE",
    "APPDATA",
    "LOCALAPPDATA",
    "ProgramData",
    "PATH",
  ])
    env[name] = process.env[name];
  const clean = helperCleanup(out, (code) =>
    audit({ action: "helper_cleanup", kind, code }),
  );
  try {
    await promisify(execFile)(
      join(folder, "csc.exe"),
      [
        "/nologo",
        "/noconfig",
        "/codepage:65001",
        "/target:winexe",
        "/platform:x64",
        "/out:" + out,
        ...refs.map((r) => "/r:" + r + ".dll"),
        ...sources,
      ],
      { env, cwd: folder, windowsHide: true, timeout: 15000 },
    );
    const child = spawn(out, args, {
      env,
      cwd: root,
      windowsHide: kind !== "Panel",
      stdio: ["pipe", "pipe", "ignore"],
    });
    child.once("exit", clean);
    child.once("error", clean);
    child.stdin.on("error", () => {});
    return child;
  } catch {
    clean();
    throw new Fault(
      kind === "Panel" ? "GUI_BUILD_FAILED" : "HOTKEY_BUILD_FAILED",
    );
  }
}
