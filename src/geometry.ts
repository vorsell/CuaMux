import { assert, int, str, type Rect, type Obj, type Session } from "./core.ts";
import type { Win } from "./wait.ts";

export const coordinate = (n: unknown) => {
  assert(typeof n === "number" && Number.isFinite(n), "BAD_COORDINATE");
  return n;
};
export const geometry = (w: Win) => JSON.stringify([w.bounds, w.display]);
export function usable(w: Win) {
  assert(
    w.state !== "WINDOW_STATE_MINIMIZED" &&
      w.onScreen &&
      w.bounds.width > 0 &&
      w.bounds.height > 0,
    "WINDOW_NOT_VISIBLE",
  );
}
export function validFrame(w: Win, s: Session, q: Obj) {
  const f = s.frame;
  assert(
    f &&
      f.id === q.frame &&
      w.id === f.target &&
      f.geometry === geometry(w) &&
      Date.now() - f.at < 30000,
    "STALE_FRAME",
  );

  return f;
}

export function boundsSpace(q: Obj) {
  if (q.bounds !== undefined) assert(typeof q.bounds === "boolean", "BAD_FLAG");
  const space = str(q.space ?? "screen").toLowerCase();
  assert(["screen", "window", "screenshot"].includes(space), "BAD_SPACE");
  if (space === "screenshot") {
    assert(q.frame !== undefined, "FRAME_REQUIRED");
    str(q.frame);
  } else assert(q.frame === undefined, "BAD_FRAME_SPACE");
  return q.bounds || q.space !== undefined || q.action === "element"
    ? space
    : undefined;
}
export type Projection = {
  space: string;
  frameId?: string;
  map: (r: Rect) => Rect | null;
};
// AX rectangles are global. Clip only in image space, rounding edges outwards.
export function projectBounds(
  w: Win,
  s: Session,
  q: Obj,
  space: string,
): Projection {
  if (space === "screen") return { space, map: (r) => r };
  const local = (r: Rect) => ({
    ...r,
    x: r.x - w.bounds.x,
    y: r.y - w.bounds.y,
  });
  if (space === "window") return { space, map: local };
  const f = validFrame(w, s, q);
  const crop = f.rect;
  return {
    space,
    frameId: f.id,
    map: (r) => {
      const p = local(r),
        x = p.x - crop.x,
        y = p.y - crop.y;
      const left = Math.floor((Math.max(0, x) * f.w) / crop.width);
      const top = Math.floor((Math.max(0, y) * f.h) / crop.height);
      const right = Math.ceil(
        (Math.min(crop.width, x + p.width) * f.w) / crop.width,
      );
      const bottom = Math.ceil(
        (Math.min(crop.height, y + p.height) * f.h) / crop.height,
      );
      if (right <= left || bottom <= top) return null;
      return { x: left, y: top, width: right - left, height: bottom - top };
    },
  };
}
export function point(
  w: Win,
  s: Session,
  q: Obj,
  x = coordinate(q.x),
  y = coordinate(q.y),
) {
  const b = w.bounds,
    space = String(q.space ?? "window").toLowerCase();
  if (space === "screenshot") {
    const f = validFrame(w, s, q);
    assert(x >= 0 && x < f.w && y >= 0 && y < f.h, "OUT_OF_BOUNDS");
    x = f.rect.x + Math.floor(((x + 0.5) * f.rect.width) / f.w);
    y = f.rect.y + Math.floor(((y + 0.5) * f.rect.height) / f.h);
  } else if (space === "screen") {
    x -= b.x;
    y -= b.y;
  } else if (space === "normalized") {
    assert(x >= 0 && x <= 1 && y >= 0 && y <= 1, "OUT_OF_BOUNDS");
    x = Math.round(x * (b.width - 1));
    y = Math.round(y * (b.height - 1));
  } else assert(space === "window", "BAD_SPACE");
  assert(
    Number.isInteger(x) &&
      Number.isInteger(y) &&
      x >= 0 &&
      y >= 0 &&
      x < b.width &&
      y < b.height,
    "OUT_OF_BOUNDS",
  );
  return { x, y };
}

export function rectangle(q: Obj, w: Win) {
  if (q.region === undefined)
    return { x: 0, y: 0, width: w.bounds.width, height: w.bounds.height };
  assert(Array.isArray(q.region) && q.region.length === 4, "BAD_REGION");
  const [x, y, width, height] = q.region.map((v) => int(v));
  assert(
    width &&
      height &&
      x + width <= w.bounds.width &&
      y + height <= w.bounds.height,
    "BAD_REGION",
  );
  return { x, y, width, height };
}
