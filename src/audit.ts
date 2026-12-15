import {
  mkdirSync,
  readFileSync,
  appendFileSync,
  readdirSync,
  statSync,
  unlinkSync,
} from "node:fs";
import { resolve, join, parse } from "node:path";
import { obj, type Obj } from "./core.ts";

type AuditPolicy = {
  logging: boolean;
  logDays: number;
  logMiB: number;
};

function ownedLogs(logs: string, name: string) {
  mkdirSync(logs, { recursive: true });
  return readdirSync(logs, { withFileTypes: true })
    .filter(
      (f) =>
        f.isFile() &&
        f.name.startsWith(name + "-") &&
        /^(manager|spacesd)-\d{4}-\d{2}-\d{2}(-\d+)?\.jsonl$/.test(f.name),
    )
    .map((f) => {
      const path = join(logs, f.name);
      return { path, stat: statSync(path) };
    })
    .sort((x, y) => y.stat.mtimeMs - x.stat.mtimeMs);
}

export function createAudit(cfg: AuditPolicy, logs: string) {
  function auditFiles() {
    return ownedLogs(logs, "manager");
  }

  function history(last: number, session?: string, owner?: string) {
    const result: Obj[] = [];
    for (const f of auditFiles()) {
      for (const line of readFileSync(f.path, "utf8")
        .trim()
        .split("\n")
        .reverse()) {
        if (!line) continue;
        const row = obj(JSON.parse(line));
        if (
          (!owner || row.owner === owner) &&
          (!session || row.session === session)
        )
          result.push(row);
        if (result.length >= last) return result;
      }
    }
    return result;
  }

  function audit(row: Obj, dir = logs, name = "manager") {
    if (!cfg.logging) return;
    try {
      const today = new Date().toISOString().slice(0, 10),
        prefix = join(dir, name + "-" + today + "-");
      const files = ownedLogs(dir, name);
      let size = 1024;
      for (const { path, stat } of files) {
        if (
          Date.now() - stat.mtimeMs > cfg.logDays * 86400000 ||
          size + stat.size > cfg.logMiB * 1048576
        ) {
          unlinkSync(path);
          continue;
        }
        size += stat.size;
      }
      const first = files[0];
      const path =
        first?.path.startsWith(prefix) &&
        first.stat.size < Math.min(524288, cfg.logMiB * 500000)
          ? first.path
          : prefix + Date.now() + ".jsonl";
      appendFileSync(
        path,
        JSON.stringify({ at: new Date().toISOString(), ...row }) + "\n",
      );
    } catch (error) {
      if ((error as NodeJS.ErrnoException)?.code === "ENOSPC") {
        console.error("AUDIT_WRITE_FAILED: DISK_FULL", {
          stage: "audit",
          volume: parse(resolve(dir)).root,
          hint: "Check free space on the log volume.",
        });
      } else {
        console.error("AUDIT_WRITE_FAILED");
      }
    }
  }

  return { auditFiles, history, audit };
}
