import { audit, cfg } from "../backend.ts";
import {
  assert,
  Fault,
  str,
  type Registry,
  type Obj,
  type Session,
} from "../core.ts";
import type { ExecutionRouter } from "../execution/router.ts";
import type { Operations } from "./operations.ts";
import type { Permissions } from "./permissions.ts";

export function panelActions(
  sessions: Registry,
  normal: ExecutionRouter,
  permissions: Permissions,
  operations: Operations,
  host: {
    pinned: () => boolean;
    pin: (v: boolean) => void;
    foreground: () => number | undefined;
    activity: () => void;
  },
) {
  const high = permissions.elevation;
  const notes = new WeakMap<Session, string>();
  const summary = async (s: Session) => {
    const target = s.target;
    const leases = [...s.leases.values()];
    const row = {
      session: s.id,
      note: notes.get(s),
      owner: s.owner.slice(0, 24),
      context: s.context,
      pid: target?.pid,
      app: target?.app,
      expires: Math.max(...leases.map((l) => l.expires)),
      ...operations.gate.summary(s.id),
    };
    if (!target) return row;
    const desktop = [normal.live, high.high.live].find(
      (x) => x && x.id === s.executor,
    )?.desktop;
    if (!desktop) return row;
    try {
      const holder = desktop.ownerOf(target),
        privilege = desktop.privilege(target);
      // This path only reads cached probe metadata. No lease or window operation.
      const probe = await desktop.ax?.probe(target, Date.now() + 10, "info");
      return {
        ...row,
        holder,
        relation: privilege.relation,
        executor: privilege.executor?.level,
        target: privilege.target?.level,
        probe: probe?.status,
        source: probe?.source,
        coverage: probe?.coverage,
        nodes: probe?.nodeCount,
      };
    } catch {
      return row;
    }
  };
  const started = Date.now();
  return {
    foreground: host.foreground,
    busy: () => operations.gate.active > 0,
    async snapshot() {
      const hotkey = await operations.key.snapshot();
      const primary = high.primary.status(),
        elevation = high.status(),
        stats = operations.status(hotkey);
      return {
        started,
        pinned: host.pinned(),
        mode: stats.execution.mode,
        queued: stats.queue.queued,
        held: stats.queue.awaitingInput,
        active: stats.execution.active,
        backend: primary.backend.state,
        port: primary.backend.port,
        compatibility: primary.compatibility?.status,
        version: primary.version,
        high: elevation.state,
        highPort: elevation.port,
        highMode: elevation.mode,
        grants: elevation.grants,
        hotkey: stats.emergencyStop,
        plans: stats.schedules,
        control: permissions.control.status({
          owner: "",
          actor: "",
          context: "",
        }),
        sessions: await Promise.all([...sessions.items.values()].map(summary)),
        requests: permissions.requests.tickets.map((t) =>
          permissions.describe(t),
        ),
      };
    },
    async apply(q: Obj) {
      const op = str(q.op, 32);
      audit({ action: "gui-action", operation: op });
      switch (op) {
        case "emergency":
        case "pause":
        case "resume":
        case "schedule":
          operations.manage({ ...q, action: op });
          return;
        case "note": {
          const s = sessions.items.get(str(q.id));
          assert(s, "SESSION_EXPIRED");
          if (q.text === "") notes.delete(s);
          else notes.set(s, str(q.text, 80));
          return;
        }
        case "session": {
          sessions.sweep();
          const s = sessions.items.get(str(q.id));
          assert(s, "SESSION_EXPIRED");
          operations.session(s, str(q.command));
          return;
        }
        case "approve":
        case "deny":
        case "reclaim":
        case "revoke":
        case "restrict":
          if (op === "approve" && operations.gate.emergency)
            assert(
              permissions.requests.tickets.some(
                (t) => t.id === q.id && t.kind === "control",
              ),
              "EMERGENCY_STOPPED",
            );
          await permissions.review(q);
          return;
        case "shutdownHigh":
        case "revokeAll":
          assert(!permissions.managerHigh && !high.single, "RESTART_REQUIRED");
          permissions.requests.cancelElevations();
          high.revokeAll(op === "shutdownHigh");
          return;
        case "pin":
          host.pin(q.value === true);
          return;
        case "wake":
          operations.gate.ensure();
          assert(!high.single, "RESTART_REQUIRED");
          host.activity();
          await normal.wake(Date.now() + cfg.startupSeconds * 1000);
          return;
        case "standby":
          assert(
            !normal.busy &&
              !operations.gate.active &&
              !operations.queue.pending &&
              ![...sessions.items.values()].some((s) => s.target),
            "SERVICE_BUSY",
          );
          normal.retire("GUI_STANDBY");
          return;
        case "quit":
          operations.stopWhenSafe();
          return;
        default:
          throw new Fault("BAD_GUI_ACTION");
      }
    },
  };
}
