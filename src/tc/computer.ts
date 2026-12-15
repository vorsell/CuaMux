import { methods } from "./compatibility.ts";
import {
  assert,
  int,
  obj,
  str,
  type Rect,
  type Target,
  type Obj,
} from "../core.ts";
import { delivery, windowRef, type PreparedInput, type Rpc } from "./types.ts";

type ShotOptions = {
  format: string;
  quality: number;
  maxDimension: number;
  region?: Rect;
  cursor: boolean;
};
export async function screenshot(
  rpc: Rpc,
  t: Target,
  options: ShotOptions,
  timeout: number,
) {
  const { region, quality, maxDimension, cursor } = options;
  const format = "IMAGE_FORMAT_" + options.format;
  const result = await rpc(
    methods.screenshot,
    {
      window: windowRef(t),
      ...(region ? { region } : {}),
      format,
      quality,
      includeCursor: cursor,
      ...(maxDimension ? { maxDimension } : {}),
    },
    timeout,
  );
  assert(result.format === format, "UNEXPECTED_FORMAT");
  const size = obj(result.imageSize);
  return {
    image: str(result.image, 24000000),
    width: int(size.width, 1),
    height: int(size.height, 1),
  };
}

type KeyEvent =
  | { kind: "type"; text: string }
  | { kind: "hotkey"; keys: string[] }
  | { kind: "down" | "up"; key: string }
  | { kind: "press"; key: string; modifiers: string[]; repeat: number };
const key = (name: string) =>
  [...name].length === 1 ? { character: name } : { named: "KEY_" + name };
const modifiers = (names: string[]) => names.map((name) => "KEY_" + name);
export function keyboard(
  t: Target,
  foreground: boolean,
  event: KeyEvent,
): PreparedInput {
  const target = { window: windowRef(t), delivery: delivery(foreground) };
  let action: Obj;
  switch (event.kind) {
    case "type":
      action = {
        type: { text: event.text, mode: "TEXT_ENTRY_MODE_KEYSTROKES" },
      };
      break;
    case "hotkey":
      action = { hotkey: { keys: event.keys.map(key) } };
      break;
    case "press":
      action = {
        press: {
          key: key(event.key),
          modifiers: modifiers(event.modifiers),
          repeat: event.repeat,
        },
      };
      break;
    default:
      action = { [event.kind]: { key: key(event.key) } };
  }
  return (rpc, ms) => rpc(methods.keyboard, { target, ...action }, ms);
}

type Point = { x: number; y: number };
type MouseEvent =
  | { kind: "move" }
  | { kind: "up" | "down"; button: string }
  | { kind: "scroll"; dx: number; dy: number }
  | {
      kind: "drag";
      to: Point;
      button: string;
      modifiers: string[];
      durationMs: number;
    }
  | { kind: "click"; button: string; modifiers: string[]; count: number };
export function pointer(
  t: Target,
  foreground: boolean,
  position: Point,
  event: MouseEvent,
): PreparedInput {
  const target = {
    window: windowRef(t),
    delivery: delivery(foreground),
    space: "COORDINATE_SPACE_WINDOW",
  };
  const button = "button" in event ? "MOUSE_BUTTON_" + event.button : undefined;
  let action: Obj;
  switch (event.kind) {
    case "move":
      action = { move: { position } };
      break;
    case "up":
    case "down":
      action = { [event.kind]: { position, button } };
      break;
    case "scroll":
      action = {
        scroll: {
          position,
          deltaX: event.dx,
          deltaY: event.dy,
          unit: "SCROLL_UNIT_LINE",
        },
      };
      break;
    case "drag":
      action = {
        drag: {
          from: position,
          to: event.to,
          button,
          modifiers: modifiers(event.modifiers),
          duration: {
            seconds: String(Math.floor(event.durationMs / 1000)),
            nanos: (event.durationMs % 1000) * 1000000,
          },
        },
      };
      break;
    case "click":
      action = {
        click: {
          position,
          button,
          modifiers: modifiers(event.modifiers),
          count: event.count,
        },
      };
  }
  return (rpc, ms) => rpc(methods.pointer, { target, ...action }, ms);
}
