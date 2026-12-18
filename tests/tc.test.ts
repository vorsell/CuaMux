import { test } from "node:test";
import a from "node:assert/strict";
import { capabilities } from "../src/tc/transport.ts";
import { activateWindow, launchApp, listWindows } from "../src/tc/windows.ts";
import { keyboard, pointer, screenshot } from "../src/tc/computer.ts";
import type { Rpc } from "../src/tc/types.ts";
import type { Obj } from "../src/core.ts";
import { setup } from "./fixture.ts";

test("adapter translates capability, window, launch and activation calls", async () => {
  const { win } = setup();
  const calls: Obj[] = [];
  const rpc: Rpc = async (method, args, timeout) => {
    calls.push({ method, args, timeout });
    if (method === "SystemService/GetCapabilities")
      return {
        version: "0.19.1",
        features: [{ name: "a11y", supported: true }],
      };
    if (method === "WindowsService/ListWindows") return { windows: [win] };
    return {};
  };
  const caps = await capabilities(rpc);
  a.equal(caps.version, "0.19.1");
  a.equal(caps.features.a11y, true);
  const [w] = await listWindows(rpc, 1000);
  a.equal(w.id, win.ref.id);
  await activateWindow(rpc, w, 2000);
  await launchApp(rpc, "D:/app.exe", 3000);
  a.deepEqual(calls.slice(2), [
    {
      method: "WindowsService/ActivateWindow",
      args: { window: win.ref },
      timeout: 2000,
    },
    {
      method: "WindowsService/LaunchApp",
      args: {
        app: { executable: "D:/app.exe" },
        delivery: "DELIVERY_FOREGROUND",
      },
      timeout: 3000,
    },
  ]);
});
test("typed input converts modifiers, special keys and duration; screenshot verifies format", async () => {
  const { s } = setup(),
    w = s.target!;
  const pass: Rpc = async (_method, args) => args;
  const keys = await keyboard(w, false, {
    kind: "hotkey",
    keys: ["CONTROL", "x"],
  })(pass, 500);
  a.deepEqual(keys.hotkey, {
    keys: [{ named: "KEY_CONTROL" }, { character: "x" }],
  });
  const drag = await pointer(
    w,
    true,
    { x: 1, y: 2 },
    {
      kind: "drag",
      to: { x: 3, y: 4 },
      durationMs: 1234,
      button: "LEFT",
      modifiers: ["SHIFT"],
    },
  )(pass, 500);
  a.deepEqual(drag.drag, {
    from: { x: 1, y: 2 },
    to: { x: 3, y: 4 },
    duration: "1.234s",
    button: "MOUSE_BUTTON_LEFT",
    modifiers: ["KEY_SHIFT"],
  });
  const opts = { format: "PNG", quality: 75, cursor: false, maxDimension: 0 };
  await a.rejects(
    screenshot(async () => ({ format: "IMAGE_FORMAT_WEBP" }), w, opts, 2000),
    /UNEXPECTED_FORMAT/,
  );
});
test("drag emits protobuf JSON duration strings at millisecond and second boundaries", async () => {
  const { s } = setup();
  for (const [durationMs, expected] of [
    [1, "0.001s"],
    [300, "0.3s"],
    [1000, "1s"],
    [3000, "3s"],
  ] as const) {
    const result = await pointer(
      s.target!,
      false,
      { x: 1, y: 1 },
      {
        kind: "drag",
        to: { x: 9, y: 9 },
        button: "LEFT",
        modifiers: [],
        durationMs,
      },
    )(async (_method, args) => args, 500);
    a.equal(JSON.parse(JSON.stringify(result)).drag.duration, expected);
  }
});
