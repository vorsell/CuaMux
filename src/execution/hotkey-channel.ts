import type { Writable } from "node:stream";
import { integrity, type ProcessLevel } from "../privilege.ts";
import type { Listener } from "../manager/hotkey-listener.ts";

// A single subscription per verified host. No client-facing protocol and no
// keyboard data. A timeout requests disarm and waits for the terminal signal.
export class HotkeyChannel {
  private pipe: Writable;
  private used = false;
  private retiring = false;
  private seq = 0;
  private query?: {
    id: number;
    answer: Promise<ProcessLevel | undefined>;
    resolve: (result?: ProcessLevel) => void;
  };
  private ended?: string;
  private onLine?: (line: string) => void;
  private finish?: (result: string) => void;
  constructor(pipe: Writable) {
    this.pipe = pipe;
  }
  receive(line: string) {
    const sample = /^HOTKEY LEVEL (\d{1,10}) (\d{1,10}) (\d{1,5})$/.exec(line);
    if (sample && this.query?.id === Number(sample[1])) {
      const pid = Number(sample[2]),
        rid = Number(sample[3]);
      this.query.resolve(pid ? { pid, rid, level: integrity(rid) } : undefined);
      return;
    }
    this.onLine?.(line);
  }
  // A check is read-only, shared between concurrent snapshots and never cached.
  readonly foreground = async () => {
    if (!this.onLine || this.retiring || !this.pipe.writable) return;
    if (this.query) return this.query.answer;
    const id = ++this.seq;
    let finish!: (sample?: ProcessLevel) => void;
    const answer = new Promise<ProcessLevel | undefined>((resolve) => {
      finish = resolve;
    });
    const timeout = setTimeout(() => this.query?.resolve(), 100);
    this.query = {
      id,
      answer,
      resolve: (sample) => {
        clearTimeout(timeout);
        this.query = undefined;
        finish(sample);
      },
    };
    this.pipe.write("HOTKEY CHECK " + id + "\n");
    return answer;
  };
  retire() {
    this.retiring = true;
    this.query?.resolve();
  }
  close(expected: boolean) {
    this.retire();
    this.ended = expected ? "HOTKEY_HOST_CLOSED" : "HOTKEY_HOST_EXITED";
    this.finish?.(this.ended);
  }
  readonly listen: Listener = async (args, signal, ready, stop) => {
    if (this.ended) return this.ended;
    if (this.retiring) return "HOTKEY_HOST_CLOSED";
    if (
      this.used ||
      signal.aborted ||
      !this.pipe.writable ||
      args.length !== 3 ||
      !/^\d{1,3} (?:[0-9]|1[0-5]) [01]$/.test(args.join(" "))
    )
      return "HOTKEY_UNAVAILABLE";
    this.used = true;
    return new Promise((done) => {
      const off = () => {
        if (this.pipe.writable) this.pipe.write("HOTKEY OFF\n");
      };
      this.finish = (result) => {
        this.query?.resolve();
        this.finish = this.onLine = undefined;
        signal.removeEventListener("abort", off);
        done(
          this.retiring && result === "HOTKEY_EXITED"
            ? "HOTKEY_HOST_CLOSED"
            : result,
        );
      };
      this.onLine = (line) => {
        const match = /^HOTKEY READY ([1-9]\d{0,9}) (\d{1,5})$/.exec(line);
        if (match && Number(match[2]) >= 0x3000 && Number(match[2]) < 0x4000)
          ready(Number(match[1]), Number(match[2]));
        if (line === "HOTKEY STOP") stop();
        if (/^HOTKEY (EXITED|CONFLICT|UNAVAILABLE)$/.test(line))
          this.finish?.("HOTKEY_" + line.slice(7));
      };
      signal.addEventListener("abort", off, { once: true });
      this.pipe.write("HOTKEY START " + args.join(" ") + "\n");
    });
  };
}
