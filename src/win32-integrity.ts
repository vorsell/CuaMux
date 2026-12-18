import koffi from "koffi";
import { integrity, type ProcessLevel } from "./privilege.ts";

const k = koffi.load("kernel32.dll"),
  security = koffi.load("advapi32.dll");
const open = k.func("uintptr_t __stdcall OpenProcess(uint32, int, uint32)");
const times = k.func(
  "int __stdcall GetProcessTimes(uintptr_t,void *,void *,void *,void *)",
);
const close = k.func("int __stdcall CloseHandle(uintptr_t)");
const error = k.func("uint32 __stdcall GetLastError()");
const token = security.func(
  "int __stdcall OpenProcessToken(uintptr_t,uint32,_Out_ uintptr_t *)",
);
const info = security.func(
  "int __stdcall GetTokenInformation(uintptr_t,int,void *,uint32,_Out_ uint32 *)",
);
const valid = security.func("int __stdcall IsValidSid(void *)");
const count = security.func(
  "uint8 * __stdcall GetSidSubAuthorityCount(void *)",
);
const sub = security.func(
  "uint32 * __stdcall GetSidSubAuthority(void *,uint32)",
);

const cache = new Map<number, ProcessLevel>();
export function processLevel(pid: number): ProcessLevel {
  const unknown = (reason: string): ProcessLevel => ({
    pid,
    level: "unknown",
    reason,
  });
  const failed = (failedAt: string) => {
    const code = error();
    return { ...unknown(code === 5 ? "access_denied" : failedAt), failedAt };
  };
  if (!Number.isInteger(pid) || pid <= 0 || pid > 0xffffffff)
    return unknown("invalid_pid");
  const h = open(0x1000, 0, pid); // PROCESS_QUERY_LIMITED_INFORMATION
  if (!h) return failed("open_process");
  try {
    const start = Buffer.alloc(8),
      rest = Buffer.alloc(24);
    if (!times(h, start, rest, rest.subarray(8), rest.subarray(16)))
      return failed("process_times");
    const created = start.readBigUInt64LE().toString();
    const cached = cache.get(pid);
    if (cached?.created === created) return cached;
    const out = [0];
    if (!token(h, 8, out)) return { ...failed("open_token"), created }; // TOKEN_QUERY
    try {
      const size = [0];
      info(out[0], 25, null, 0, size); // TokenIntegrityLevel
      if (!size[0] || size[0] > 4096)
        return { ...failed("token_size"), created };
      const label = Buffer.alloc(size[0]);
      if (!info(out[0], 25, label, label.length, size))
        return { ...failed("token_information"), created };
      const sid = koffi.decode(label, "void *");
      if (!sid || !valid(sid)) return { ...unknown("invalid_sid"), created };
      const n = koffi.decode(count(sid), "uint8") as number;
      if (!n) return { ...unknown("empty_sid"), created };
      const rid = koffi.decode(sub(sid, n - 1), "uint32") as number;
      const result = { pid, created, rid, level: integrity(rid) };
      cache.delete(pid);
      if (cache.size >= 256) cache.delete(cache.keys().next().value!);
      cache.set(pid, result);
      return result;
    } finally {
      close(out[0]);
    }
  } finally {
    close(h);
  }
}
