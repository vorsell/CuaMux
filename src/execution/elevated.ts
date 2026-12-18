import { execFile, spawn } from "node:child_process";
import { promisify } from "node:util";
import { readFileSync, writeFileSync, unlinkSync } from "node:fs";
import { helperCleanup } from "../helper-files.ts";
import { createInterface } from "node:readline";
import { join, resolve, dirname } from "node:path";
import { createHash, randomUUID } from "node:crypto";
import {
  Backend,
  audit,
  cfg,
  runtime,
  root,
  verifyBinary,
  available,
} from "../backend.ts";
import { assert, Fault, secret } from "../core.ts";
import { integrity } from "../privilege.ts";
import type { Startup } from "../startup.ts";
import { connector } from "../tc/transport.ts";
import { HotkeyChannel } from "./hotkey-channel.ts";
import { WindowChannel } from "./window-channel.ts";
import { methods } from "../tc/compatibility.ts";

const allowed = new Set<string>([
  methods.list,
  methods.activate,
  methods.screenshot,
  methods.keyboard,
  methods.pointer,
  methods.tree,
  methods.act,
]);
export const hostHash =
  "1388a0b38bfd1195a3c738d895fb71cffa79a201081e576110dfcc1d5195d083";
export const pinned =
  "73b1ed678ff994ba91d963f92099137e9222079220e33c1c7d7918edb25ad0f7";
export function hostSources() {
  return ["ElevationHost", "ElevatedStop", "StopHotkey", "StopChord"].map(
    (name) =>
      readFileSync(join(root, "native", name + ".cs"), "utf8").replaceAll(
        "\r\n",
        "\n",
      ),
  );
}
export class ElevatedBackend extends Backend {
  hotkey?: HotkeyChannel;
  override get pid() {
    return this.level?.pid;
  }
  constructor(exit: () => void) {
    super(exit, {
      port: cfg.elevation.port,
      runtime: join(runtime, "high"),
      logs: join(cfg.cuaLogs, "high"),
    });
  }
  override async start(startup: Startup) {
    assert(verifyBinary() === pinned, "UNAPPROVED_ELEVATED_BINARY");
    const file = resolve(cfg.spacesd);
    assert(
      !/[\r\n\0]/.test(file) && /^[a-z]:\\/i.test(file),
      "BAD_BINARY_PATH",
    );
    const port = (this.options.port = await startup.wait("port", () =>
      available(this.options.port),
    ));
    const address = "127.0.0.1:" + port;
    const token = secret();
    const connect = await startup.wait("sdk", async () => {
      const open = await connector(
        cfg.sdk,
        address,
        token,
        join(this.options.logs, "sdk"),
      );
      if (this.closing) {
        open.dispose();
        throw new Fault("STOPPING");
      }
      this.dispose = open.dispose;
      return open;
    });
    const dir = process.env.SystemRoot!;
    const compiler = join(
      dir,
      "Microsoft.NET",
      "Framework64",
      "v4.0.30319",
      "csc.exe",
    );
    const exe = join(runtime, "TCM-Elevation-" + randomUUID() + ".exe");
    const checked = hostSources();
    assert(
      createHash("sha256").update(checked.join("\0")).digest("hex") ===
        hostHash,
      "HOST_PIN_MISMATCH",
    );
    const env = { ...process.env };
    for (const name of Object.keys(env))
      if (
        /^(?:CUA_|TCM_|COR_|COMPLUS_|CORECLR_|DOTNET_|NODE_OPTIONS)/i.test(name)
      )
        delete env[name];
    const clean = helperCleanup(exe, (code) =>
      audit({ action: "helper_cleanup", kind: "Elevation", code }),
    );
    try {
      await startup.wait("compile", async () => {
        try {
          const sources: string[] = [];
          try {
            for (const content of checked) {
              const source = exe + "." + sources.length + ".cs";
              writeFileSync(source, content, { flag: "wx" });
              sources.push(source);
            }
            await promisify(execFile)(
              compiler,
              [
                "/nologo",
                "/noconfig",
                "/r:System.dll",
                "/r:System.Core.dll",
                "/r:System.Windows.Forms.dll",
                "/main:ElevationHost",
                "/codepage:65001",
                "/target:exe",
                "/platform:x64",
                "/out:" + exe,
                ...sources,
              ],
              {
                env,
                cwd: dirname(compiler),
                windowsHide: true,
                timeout: startup.remaining(),
              },
            );
          } finally {
            for (const source of sources) unlinkSync(source);
          }
        } catch {
          throw new Fault("ELEVATION_BUILD_FAILED");
        }
        if (this.closing) {
          clean();
          throw new Fault("STOPPING");
        }
      });
      assert(!this.closing, "STOPPING");
      const child = (this.child = spawn(exe, [], {
        env,
        stdio: ["pipe", "pipe", "ignore"],
        windowsHide: true,
      }));
      const channel = new WindowChannel(child.stdin);
      const hotkey = (this.hotkey = new HotkeyChannel(child.stdin));
      this.window = channel.submit;
      child.once("exit", () => {
        hotkey.close(this.closing);
        channel.close();
        clean();
        if (!this.closing && this.client) this.exit();
      });
      child.stdin.on("error", () => {});
      await startup.wait(
        "uac",
        () =>
          new Promise<void>((ok, fail) => {
            child.once("error", () => {
              clean();
              fail(new Fault("UAC_FAILED"));
            });
            child.once("exit", () => fail(new Fault("HIGH_HOST_EXITED")));
            const reader = createInterface({ input: child.stdout });
            reader.once("line", (line) => {
              const ready = /^READY (\d+) (\d+)$/.exec(line);
              if (!ready || Number(ready[2]) < 12288) {
                fail(
                  new Fault(
                    /^ERR [A-Z_]{1,40}$/.test(line)
                      ? line.slice(4)
                      : "HIGH_UNVERIFIED",
                  ),
                );
                return;
              }
              this.level = {
                pid: Number(ready[1]),
                level: integrity(Number(ready[2])),
                rid: Number(ready[2]),
              };
              reader.on("line", (value) => {
                if (value.startsWith("HOTKEY ")) hotkey.receive(value);
                else channel.receive(value);
              });
              ok();
            });
            child.stdin.write([port, token, file, ""].join("\n"));
          }),
      );
      await this.handshake(startup, connect, child, () => false);
      const call = this.client!;
      this.client = (method, args, timeout) => {
        assert(allowed.has(method), "ELEVATED_METHOD_DENIED");
        return call(method, args, timeout);
      };
    } catch (e) {
      if (!this.child) clean();
      throw e;
    }
  }
  protected override stopChild() {
    // EOF also reaches the privileged host if the Manager crashes.
    this.hotkey?.retire();
    this.child?.stdin?.end();
  }
}
