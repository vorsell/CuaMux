import koffi from "koffi";
import { assert, type Obj } from "../core.ts";
import { readScope } from "../scope.ts";
import type { Caller } from "./control.ts";
const k = koffi.load("kernel32.dll");
const open = k.func(
  "intptr_t __stdcall CreateFileW(str16,uint32,uint32,void *,uint32,uint32,void *)",
);
const pid = k.func(
  "int __stdcall GetNamedPipeServerProcessId(intptr_t, _Out_ uint32 *)",
);
const close = k.func("int __stdcall CloseHandle(intptr_t)");
const session = k.func(
  "int __stdcall ProcessIdToSessionId(uint32, _Out_ uint32 *)",
);

// Node exposes no Windows HANDLE on its accepted net.Socket. During an
// administrative request, check a fresh caller-owned pipe in the same logon
// session. Only open the fixed local name with identification-level SQOS.
function peer(name: unknown) {
  assert(
    typeof name === "string" && /^[a-f0-9]{64}$/.test(name),
    "CALLER_UNVERIFIED",
  );
  const h = open(
    "\\\\.\\pipe\\tcm-proof-" + name,
    0xc0000000,
    0,
    null,
    3,
    0x00110000,
    null,
  );
  assert(h !== -1 && h !== -1n, "CALLER_UNVERIFIED");
  try {
    const client = [0],
      a = [0],
      b = [0];
    assert(
      pid(h, client) &&
        session(client[0], a) &&
        session(process.pid, b) &&
        a[0] === b[0],
      "CALLER_UNVERIFIED",
    );
    return client[0];
  } finally {
    close(h);
  }
}
export function caller(q: Obj): Caller {
  const scope = readScope(q);
  const c: Caller = {
    ...scope,
    actor:
      typeof q.actor === "string" && /^[0-9a-f]{64}$/.test(q.actor)
        ? q.actor
        : "",
    proof: typeof q.controlProof === "string" ? q.controlProof : undefined,
  };
  if (q.peerPipe !== undefined) c.peer = peer(q.peerPipe);
  return c;
}
