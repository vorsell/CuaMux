import { createInterface } from "node:readline";
import { randomUUID } from "node:crypto";
import { existsSync } from "node:fs";
import { join } from "node:path";
import { cfg, root, audit } from "../backend.ts";
import { assert, Fault, obj, str, type Obj } from "../core.ts";
import { companion } from "./companion.ts";

type Child = Awaited<ReturnType<typeof companion>>;
type PanelActions = {
  snapshot: () => Promise<Obj>;
  apply: (q: Obj) => Promise<void>;
  busy: () => boolean;
  foreground: () => number | undefined;
};
const available = () =>
  [
    "Panel.cs",
    "Accessibility.cs",
    "Views.cs",
    "Sessions.cs",
    "Permissions.cs",
    "Settings.cs",
    "strings.json",
  ].every((p) => existsSync(join(root, "gui", p)));
const code = (e: unknown) => (e instanceof Fault ? e.code : "GUI_UNAVAILABLE");

export function guardPanel(
  policy: string,
  pid: number | undefined,
  foreground: number | undefined,
  secure: boolean,
  target: number,
  input: boolean,
) {
  if (!pid) return;
  if (secure && input) throw new Fault("GUI_CONFIRMATION_ACTIVE");
  if (target === pid || (input && foreground === pid))
    assert(
      policy === "allow" || (policy === "readOnly" && !input),
      "GUI_PROTECTED",
    );
}

// Only this child's inherited stdout can initiate UI decisions. No public
// client message, including a display request, is forwarded to that channel.
export class Gui {
  private actions: PanelActions;
  private child?: Child;
  private starting?: Promise<void>;
  private serial: Promise<unknown> = Promise.resolve();
  private closed = false;
  private ready = false;
  private focused = false;
  private visible = false;
  private intended = false;
  private page = "sessions";
  private language = cfg.gui.language;
  private lastError?: string;
  private restarting?: NodeJS.Timeout;
  private attempts: number[] = [];
  private next = 0;
  private updating = false;
  private modal?: { nonce: string; command: Obj };
  private displayed?: { id: string; resolve: () => void };
  private bootMode: string =
    cfg.gui.enabled && cfg.gui.startWithManager ? cfg.gui.startupMode : "off";
  private announced = new Set<string>();
  constructor(actions: PanelActions) {
    this.actions = actions;
  }
  get running() {
    return !!(this.child || this.starting || this.restarting);
  }
  status() {
    return {
      available: available(),
      running: this.ready,
      pid: this.child?.pid,
      visible: this.visible,
      focused:
        this.visible &&
        (this.actions.foreground() ?? (this.focused ? this.child?.pid : 0)) ===
          this.child?.pid,
      tray: this.ready && !this.visible,
      startupMode: this.bootMode,
      language: this.language,
      selfPolicy: cfg.gui.selfPolicy,
      restarting: !!this.restarting,
      attempts: this.attempts.length,
      lastError: this.lastError,
    };
  }
  guard(pid: number, input: boolean, foreground: boolean) {
    guardPanel(
      cfg.gui.selfPolicy,
      this.child?.pid,
      this.child && input && foreground ? this.actions.foreground() : undefined,
      !!this.modal,
      pid,
      input,
    );
  }
  async boot(mode: unknown) {
    if (mode != null) {
      assert(
        mode === "off" || mode === "window" || mode === "tray",
        "BAD_GUI_MODE",
      );
      this.bootMode = mode;
    }
    if (this.bootMode !== "off") {
      try {
        await this.command(
          { op: this.bootMode === "tray" ? "tray" : "show" },
          true,
        );
      } catch (e) {
        this.fail(code(e));
      }
    }
  }
  private fail(reason: string) {
    this.lastError = reason;
    audit({ action: "gui", code: reason });
  }
  private send(v: Obj) {
    if (this.child?.stdin.writable)
      this.child.stdin.write(JSON.stringify(v) + "\n");
  }
  private async open() {
    if (this.ready) return;
    if (this.starting) return this.starting;
    this.starting = this.launch();
    try {
      await this.starting;
    } finally {
      this.starting = undefined;
    }
  }
  private async launch() {
    assert(available(), "GUI_UNAVAILABLE");
    const child = await companion("Panel", []);
    if (this.closed) {
      child.stdin.end();
      return;
    }
    this.child = child;
    await new Promise<void>((resolve, reject) => {
      const timeout = setTimeout(() => {
        child.kill();
        reject(new Fault("GUI_TIMEOUT"));
      }, 6000);
      const finish = () => {
        clearTimeout(timeout);
        if (this.child !== child) return;
        const unexpected = this.ready && !this.closed;
        this.child = undefined;
        this.ready = false;
        this.focused = false;
        this.visible = false;
        this.modal = undefined;
        this.displayed?.resolve();
        reject(new Fault("GUI_EXITED"));
        if (unexpected) {
          this.fail("GUI_EXITED");
          this.recover();
        }
      };
      child.once("exit", finish);
      child.once("error", finish);
      createInterface({ input: child.stdout }).on("line", (line) => {
        if (this.child !== child || this.closed) return;
        try {
          const v = obj(JSON.parse(line));
          if (v.op === "ready") {
            clearTimeout(timeout);
            this.ready = true;
            this.lastError = undefined;
            this.next = 0;
            resolve();
            this.refresh();
          } else if (this.ready)
            void this.fromPanel(v).catch((e) => {
              this.send({ type: "error", error: code(e) });
            });
        } catch {
          this.fail("GUI_PROTOCOL");
        }
      });
      this.send({
        type: "init",
        theme: cfg.gui.theme,
        language: this.language,
        closeToTray: cfg.gui.closeToTray,
        minimizeToTray: cfg.gui.minimizeToTray,
      });
    });
  }
  private recover() {
    if (!cfg.gui.restartOnCrash || this.closed || this.restarting) return;
    const now = Date.now();
    this.attempts = this.attempts.filter(
      (t) => now - t < cfg.gui.restartWindowSeconds * 1000,
    );
    if (this.attempts.length >= cfg.gui.restartLimit) {
      this.fail("GUI_RESTART_LIMIT");
      return;
    }
    this.attempts.push(now);
    this.restarting = setTimeout(() => {
      this.restarting = undefined;
      void this.command(
        { op: this.intended ? "show" : "tray", page: this.page },
        true,
      ).catch((e) => {
        this.fail(code(e));
        this.recover();
      });
    }, 600);
  }
  private async fromPanel(v: Obj) {
    if (v.op === "visibility") {
      this.intended = this.visible = v.visible === true;
      this.focused = this.visible && v.focused === true;
      if (this.displayed && v.id === this.displayed.id)
        this.displayed.resolve();
      return;
    }
    if (v.op === "language") {
      if (v.value === "zh" || v.value === "en") this.language = v.value;
      return;
    }
    if (v.op === "exit") {
      if (!this.modal) this.end();
      return;
    }
    if (v.op === "ask") {
      assert(!this.modal && !this.actions.busy(), "GUI_BUSY");
      this.modal = { nonce: randomUUID(), command: obj(v.command) };
      this.send({ type: "confirm", nonce: this.modal.nonce });
      return;
    }
    let command: Obj;
    if (v.op === "answer") {
      const m = this.modal;
      assert(m && m.nonce === v.nonce, "GUI_CONFIRMATION_REQUIRED");
      this.modal = undefined;
      if (!v.yes) return;
      command = m.command;
    } else {
      assert(
        [
          "pause",
          "emergency",
          "revoke",
          "reclaim",
          "deny",
          "revokeAll",
          "shutdownHigh",
          "standby",
          "note",
        ].includes(String(v.op)),
        "GUI_CONFIRMATION_REQUIRED",
      );
      command = v;
    }
    await this.actions.apply(command);
    this.send({ type: "success" });
    this.next = 0;
    this.refresh();
  }
  refresh() {
    if (
      !this.ready ||
      this.closed ||
      this.updating ||
      Date.now() < this.next ||
      this.child?.stdin.writableNeedDrain
    )
      return;
    this.next = Date.now() + 1000;
    this.updating = true;
    const current = this.child;
    void this.actions
      .snapshot()
      .then((data) => {
        if (this.child !== current || !this.ready) return;
        this.send({ type: "state", ...data });
        const pending = (data.requests as Obj[]).filter(
          (r) => r.confirmation === "dialog" && r.state === "pending",
        );
        const fresh = pending.find(
          (r) => !this.announced.has(String(r.requestId)),
        );
        this.announced = new Set(pending.map((r) => String(r.requestId)));
        if (fresh && !this.modal)
          this.send({ type: "notify", requestId: fresh.requestId });
      })
      .catch(() => this.fail("GUI_STATUS_FAILED"))
      .finally(() => {
        this.updating = false;
      });
  }
  private end() {
    clearTimeout(this.restarting);
    this.restarting = undefined;
    this.ready = false;
    this.modal = undefined;
    this.child?.stdin.end();
  }
  close() {
    this.closed = true;
    this.end();
  }
  command(q: Obj, internal = false) {
    const run = this.serial.then(() => this.display(q, internal));
    this.serial = run.catch(() => {});
    return run;
  }
  private async display(q: Obj, internal: boolean) {
    const op = q.op ?? "show";
    assert(!this.closed, "STOPPING");
    assert(!this.modal, "GUI_CONFIRMATION_ACTIVE");
    assert(
      ["show", "hide", "exit", "restart"].includes(String(op)) ||
        (internal && op === "tray"),
      "BAD_GUI_ACTION",
    );
    if (q.page !== undefined)
      assert(
        ["sessions", "permissions", "settings"].includes(str(q.page)),
        "BAD_GUI_PAGE",
      );
    if (q.requestId !== undefined)
      assert(/^[a-f0-9-]{36}$/.test(str(q.requestId)), "BAD_REQUEST_ID");
    clearTimeout(this.restarting);
    this.restarting = undefined;
    if (op === "restart" || op === "exit" || (this.child && !this.ready)) {
      const child = this.child;
      this.end();
      if (child && child.exitCode === null)
        await new Promise<void>((resolve) => {
          const t = setTimeout(() => {
            if (this.child === child) child.kill();
          }, 1200);
          child.once("exit", () => {
            clearTimeout(t);
            resolve();
          });
        });
    }
    if (op === "exit" || (op === "hide" && !this.ready)) return this.status();
    try {
      await this.open();
    } catch (e) {
      this.fail(code(e));
      throw e;
    }
    assert(this.ready, "GUI_UNAVAILABLE");
    this.page = q.requestId ? "permissions" : String(q.page ?? this.page);
    if (op !== "restart") this.intended = op !== "hide" && op !== "tray";
    const id = randomUUID();
    await new Promise<void>((resolve, reject) => {
      const t = setTimeout(() => {
        this.displayed = undefined;
        reject(new Fault("GUI_DISPLAY_TIMEOUT"));
      }, 3000);
      this.displayed = {
        id,
        resolve: () => {
          clearTimeout(t);
          this.displayed = undefined;
          resolve();
        },
      };
      this.send({
        type: "display",
        id,
        visible: this.intended,
        page: this.page,
        requestId: q.requestId,
      });
    });
    assert(this.ready, "GUI_EXITED");
    return this.status();
  }
}
