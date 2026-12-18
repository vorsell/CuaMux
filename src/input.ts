import * as computer from "./tc/computer.ts";
import { Fault, assert, int, str, type Obj, type Session } from "./core.ts";
import { coordinate, point } from "./geometry.ts";
import { validateWait, type Win } from "./wait.ts";

import { treeActions, validateTree } from "./tree.ts";

export const pairedInput = ["hold", "keydown", "keyup", "down", "up"];
const foregroundOnly = [
  "focus",
  "minimize",
  "maximize",
  "restore",
  "resize",
  "move-window",
  "close",
  "move",
  ...pairedInput,
];
const pointer = [
  "click",
  "double",
  "right",
  "middle",
  "move",
  "scroll",
  "drag",
  "down",
  "up",
];
const keyboard = ["type", "hotkey", "key", "hold", "keydown", "keyup"];
const supported = [
  ...treeActions,
  "set",
  "info",
  "shot",
  "wait",
  "wait-pointer-inside",
  "wait-focus",
  "wait-change",
  "wait-stable",
  "wait-window",
  ...keyboard,
  ...pointer,
  ...foregroundOnly,
];

export function isKeyboard(action: string) {
  return keyboard.includes(action);
}

export function isInput(action: string) {
  return action === "set" || pointer.includes(action) || isKeyboard(action);
}

export function isElementInput(q: Obj) {
  return (
    q.action === "set" ||
    (q.action === "click" && (q.id !== undefined || q.snapshotId !== undefined))
  );
}
function validateElementInput(q: Obj) {
  assert(q.snapshotId !== undefined, "SNAPSHOT_REQUIRED");
  str(q.snapshotId);
  assert(q.id !== undefined, "ELEMENT_REQUIRED");
  if (typeof q.id === "number") int(q.id);
  else str(q.id, 128);
  assert(
    ![
      "x",
      "y",
      "x2",
      "y2",
      "button",
      "space",
      "frame",
      "count",
      "refresh",
      "text",
      "node",
    ].some((k) => k in q) &&
      (q.modifiers === undefined ||
        (Array.isArray(q.modifiers) && !q.modifiers.length)),
    "BAD_ELEMENT_ACTION",
  );
  if (q.action === "set") {
    assert(typeof q.value === "string", "VALUE_REQUIRED");
    if (q.value !== "") str(q.value, 8192);
  } else assert(q.value === undefined, "BAD_ELEMENT_ACTION");
  assert(!int(q.retries ?? 0, 0, 2), "RETRY_NOT_SAFE");
}

export function plan(q: Obj, group = false, regexLimit?: number) {
  const a = str(q.action);
  if (a === "scroll-into-view")
    throw new Fault("UNSUPPORTED", { action: a, dispatched: false });
  assert(supported.includes(a), "UNKNOWN_ACTION");
  if (q.diagnostic !== undefined)
    assert(
      a === "info" && typeof q.diagnostic === "boolean",
      "BAD_DIAGNOSTIC_ACTION",
    );
  validateWait(q, isInput(a));
  validateTree(q, regexLimit);
  if (isElementInput(q)) validateElementInput(q);
  else if (isInput(a))
    assert(
      q.id === undefined && q.snapshotId === undefined,
      "BAD_ELEMENT_ACTION",
    );
  for (const k of ["foreground", "cursor", "shot", "confirm"])
    if (k in q) assert(typeof q[k] === "boolean", "BAD_FLAG");
  if (foregroundOnly.includes(a))
    assert(q.foreground === true, "FOREGROUND_REQUIRED");
  if (["down", "up", "keydown", "keyup"].includes(a))
    assert(group, "PAIR_REQUIRES_BATCH");
  if (a === "close") assert(q.confirm === true, "CONFIRM_REQUIRED");
  return a;
}

const mod = (s: unknown) => {
  const k = str(s).toUpperCase();
  assert(["CTRL", "CONTROL", "ALT", "SHIFT"].includes(k), "BAD_MODIFIER");
  return k === "CTRL" ? "CONTROL" : k;
};
function key(v: unknown) {
  const s = str(v, 40);
  if ([...s].length === 1) return s;
  const k = s
    .toUpperCase()
    .replace(/^CTRL$/, "CONTROL")
    .replace(/^ESC$/, "ESCAPE")
    .replace(/^(ARROW|PAGE)(UP|DOWN|LEFT|RIGHT)$/, "$1_$2");
  assert(
    /^(CONTROL|SHIFT|ALT|BACKSPACE|TAB|ENTER|ESCAPE|INSERT|HOME|END|PAGE_UP|PAGE_DOWN|ARROW_(LEFT|RIGHT|UP|DOWN)|DELETE|SPACE|CAPS_LOCK|F([1-9]|1[0-9]|2[0-4]))$/.test(
      k,
    ),
    "BAD_KEY",
  );
  return k;
}

export function input(w: Win, s: Session, q: Obj, act: string) {
  const foreground = !!q.foreground;
  const modifiers =
    q.modifiers === undefined
      ? []
      : (() => {
          assert(Array.isArray(q.modifiers), "BAD_MODIFIER");
          return q.modifiers.map(mod);
        })();
  if (isKeyboard(act)) {
    if (act === "type")
      return computer.keyboard(w, foreground, {
        kind: "type",
        text: str(q.text, 8192),
      });
    if (act === "hotkey") {
      assert(
        Array.isArray(q.keys) && q.keys.length >= 2 && q.keys.length <= 8,
        "BAD_HOTKEY",
      );
      return computer.keyboard(w, foreground, {
        kind: "hotkey",
        keys: q.keys.map(key),
      });
    }
    if (act === "keydown" || act === "keyup" || act === "hold")
      return computer.keyboard(w, foreground, {
        kind: act === "keyup" ? "up" : "down",
        key: key(q.key),
      });
    return computer.keyboard(w, foreground, {
      kind: "press",
      key: key(q.key),
      modifiers,
      repeat: int(q.count ?? 1, 1, 20),
    });
  }
  const position = point(w, s, q);
  const btn = str(
    ({ right: "right", middle: "middle" } as Record<string, string>)[act] ??
      q.button ??
      "left",
  ).toUpperCase();
  assert(["LEFT", "RIGHT", "MIDDLE"].includes(btn), "BAD_BUTTON");
  switch (act) {
    case "move":
      return computer.pointer(w, foreground, position, { kind: "move" });
    case "up":
    case "down":
      return computer.pointer(w, foreground, position, {
        kind: act,
        button: btn,
      });
    case "scroll":
      return computer.pointer(w, foreground, position, {
        kind: "scroll",
        dx: int(q.dx ?? 0, -100, 100),
        dy: int(q.dy ?? 0, -100, 100),
      });
    case "drag":
      return computer.pointer(w, foreground, position, {
        kind: "drag",
        to: point(w, s, q, coordinate(q.x2), coordinate(q.y2)),
        button: btn,
        modifiers,
        durationMs: int(q.duration ?? 300, 1, 3000),
      });
    default:
      return computer.pointer(w, foreground, position, {
        kind: "click",
        button: btn,
        modifiers,
        count: act === "double" ? 2 : int(q.count ?? 1, 1, 3),
      });
  }
}
