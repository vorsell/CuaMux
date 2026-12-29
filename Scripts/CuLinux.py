"""Minimal Linux client. One interactive or JSON-lines session owns one in-memory credential."""
import json
import os
from pathlib import Path
import subprocess
import sys
import uuid


ROOT = Path(__file__).resolve().parents[1]


def image(root, name):
    return root / "Results" / "bin" / name / "release" / name


class Client:
    def __init__(self, root=ROOT, *, name="Linux", owner=None):
        self._exe = image(root, "CuaMux.Client")
        self._identity = {"owner": owner or uuid.uuid4().hex, "context": "default", "name": name}
        self._instance = None

    def send(self, action, **options):
        command = {"action": action, **options}
        request = {"identity": self._identity, "command": command, "instance": self._instance}
        result = subprocess.run([self._exe, "--stdio"], text=True, encoding="utf-8",
                                input=json.dumps(request) + "\n", capture_output=True,
                                timeout=10 + options.get("timeoutMs", 15000) / 1000)
        if not result.stdout:
            raise RuntimeError(f"Client exited with code {result.returncode}")
        envelope = json.loads(result.stdout)
        if envelope.get("credential"):
            self._identity["credential"] = envelope["credential"]
            self._instance = envelope["instance"]
        # Never print bridge credentials or bindings. Keep a stale actor pinned to
        # its original Manager until the caller explicitly starts a fresh Client.
        reply = envelope["reply"]
        if envelope.get("base64"):
            reply["base64"] = envelope["base64"]
        return reply


def main():
    if sys.platform != "linux" or os.getuid() == 0:
        raise SystemExit("Use an ordinary Linux login.")
    if sys.argv[1:] and sys.argv[1:] not in (["doctor"], ["status"]):
        raise SystemExit("Use status, doctor, or send JSON commands on stdin.")
    client = Client()
    if sys.argv[1:]:
        reply = client.send(sys.argv[1])
        print(json.dumps(reply, ensure_ascii=False))
        return 0 if reply["ok"] else 1
    interactive = sys.stdin.isatty()
    if interactive:
        print('Simulation only. Enter JSON, e.g. {"action":"start","gui":"window"}. Ctrl+D ends this client.')
    success = True
    for line in sys.stdin:
        if not line.strip():
            continue
        try:
            reply = client.send(**json.loads(line))
        except (TypeError, ValueError):
            reply = {"ok": False, "code": "INVALID_COMMAND"}
        success &= reply["ok"]
        print(json.dumps(reply, ensure_ascii=False), flush=True)
    return 0 if success else 1


if __name__ == "__main__":
    sys.exit(main())
