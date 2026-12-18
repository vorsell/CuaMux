# Setup and configuration

[Home](../../README.md#english) · [中文](../cn/setup.md)

[First run](#first-run) · [Local configuration](#local-configuration) · [Service checks](#service-checks) · [Troubleshooting startup](#troubleshooting-startup)

## First run

Use PowerShell 7.2+ (`pwsh`), Node.js 24.12+ and npm on Windows x64. Run the following from the project root. TCM runs TypeScript source directly, so a build of `dist/` is optional.

```powershell
./scripts/setup.ps1
cu version
cu doctor -Json
```

The [setup script](../../scripts/setup.ps1) runs `npm ci --ignore-scripts` to install Koffi and other project dependencies when `node_modules/` is absent. It looks for an existing Node.js installation and SDK before installing missing components.

| Component | Tested version | Default install location |
|---|---|---|
| `@trycua/cua` | 0.31.22 | `tools/sdk/node_modules/@trycua/cua/dist/index.js` |
| [cua-spacesd](https://github.com/trycua/cua/releases/tag/cua-spacesd-v0.19.1) | 0.19.1, Windows x64 | `tools/cua-spacesd.exe` |

SDK discovery checks project dependencies, `tools/sdk`, the Node.js directory, the user's npm directory and the directory containing `cua.cmd`, in order. Automatic downloads target the default paths. Setup uses the official npm registry and checks the executable's SHA256 before moving it into place. For a custom binary, supply its path and a digest from a trusted release.

- To use a proxy, set `TCM_SETUP_PROXY` or run `./scripts/setup.ps1 -Proxy $env:HTTPS_PROXY` with a valid proxy URL in that variable. Keep local settings out of the repository.
- If dependencies are already present, `./scripts/setup.ps1 -Offline` checks them without downloading files or creating local configuration.
- Setup imports `cu` into the current shell. In another terminal run `Import-Module ./scripts/cu.psm1`. With `npm run setup`, the alias stays in the child process.

## Local configuration

Environment variables override `config/user.local.json`, which overrides the [defaults](../../config/default.json). Online setup copies the [example](../../config/example.local.json) if the local file is missing. Supply only the fields you need. Nested objects merge by key. Keep the key casing and JSON types intact.

```json
{
  "spacesd": "./tools/cua-spacesd.exe",
  "screenshotDir": "./screenshots",
  "results": { "pageChars": 4000 },
  "accessibility": {
    "probeMode": "async",
    "probeWaitMs": 200,
    "probeTimeoutMs": 1500,
    "firstProbeTimeoutMs": 3000,
    "asyncProbeTimeoutMs": 8000
  }
}
```

When upgrading from 0.2, remove `probeOnAcquire` from local overrides. Set `probeMode` to `sync` for synchronous binding or `off` to disable automatic probing. Setup leaves existing overrides untouched. See [capability probes](accessibility.md#capability-probes).

| Setting | Environment variable |
|---|---|
| `node` | `TCM_NODE` |
| `sdk` | `TCM_SDK` |
| `spacesd` | `TCM_SPACESD` |
| `sha256` | `TCM_SHA256` |
| `cuaLogs` | `TCM_CUA_LOGS` |
| `port` | `TCM_PORT` |
| `screenshotDir` | `TCM_SCREENSHOT_DIR` |
| `results.pageChars` | `TCM_PAGE_CHARS` |

Relative paths in configuration start at the project root. Point `node` to `node.exe` and `sdk` to the JavaScript entry point. The local backend uses port 3211 by default. `cu config` shows resolved settings for this invocation. After a server configuration change, check `cu sessions -All` and stop the idle instance with `cu stop`. The next acquisition loads the changes.

## Service checks

```powershell
cu config
cu status
cu doctor -Live -Json
(cu status).compatibility
```

Plain `doctor` checks Node, SDK presence, native bindings and the binary hash without starting a service. Expect `compatibility=null` when `manager=offline` or `standby`. A null `portBusy` means listener information was unavailable. `-Live` wakes TC and checks loaded components without binding a window or sending input. `backend.lastError` records a backend failure until a successful wake.

- `sdkVersion` describes the file on disk. `compatibility.sdkVersion` describes the loaded SDK. Check `rpc.missing` for missing methods and `disabled` for unavailable calls.
- `ok` means the inventory and capability checks passed. `partial` indicates unknowns and `degraded` indicates missing functionality. Test delivery in the target app. A backend reporting `background_input=false` rejects background input.
- Launch, connection and capability checks share a 14-second default deadline after the startup mutex is acquired. Normal requests and individual RPCs default to 60 and 8 seconds respectively.

## Troubleshooting startup

| Symptom | Check |
|---|---|
| `NODE_NOT_FOUND` or `SDK_NOT_FOUND` | Check resolved file paths in `cu config` and any environment overrides. |
| `INCOMPLETE_DEPENDENCIES` | Stop the idle service, then run `npm ci --ignore-scripts`. This rebuilds the project dependency directory. |
| `UNEXPECTED_SPACESD_BINARY` | Verify source, architecture, release and published SHA256. Keep verification enabled. |
| `START_TIMEOUT` or `START_FAILED` | Inspect `details.stage`, `attempts` and `lastCode` for launch, verification, SDK loading, connection or capability issues. |
| `PORT_IN_USE` or `START_BUSY` | Check the local port or wait for another startup to finish. |
| `SDK_INCOMPATIBLE`, `PROTOCOL_INCOMPATIBLE` or `BACKEND_INCOMPATIBLE` | Check SDK and server versions, protocol major version and window support. |
| `IPC_ACCESS_DENIED` | Check the Windows user, caller sandbox and named pipe permissions, then run `cu status`. |

Continue with [sessions and windows](usage.md) or [logs and errors](advanced.md#logs-and-errors).
