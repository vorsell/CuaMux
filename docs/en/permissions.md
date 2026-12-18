# Management and elevation

[Home](../../README.md#english) · [Advanced usage](advanced.md) · [中文](../cn/permissions.md)

[Elevate a window session](#elevate-a-window-session) · [Policies and requirements](#policies-and-requirements)

**Management control** covers service administration and access across sessions. **Elevation** lets an approved window session use an elevated executor. Each has its own grant. Changing `-Owner` does not transfer a management credential.

| Task | Command |
|---|---|
| Check ownership, idle time and takeover eligibility | `cu control -Status` |
| Request, renew or return control | `cu control -Acquire`, `cu control -Renew`, `cu control -Release` |
| List your requests or inspect one | `cu request -List`, `cu request -Status -RequestId $id` |
| Cancel a request | `cu request -Cancel -RequestId $id` |
| List all requests or deny one as controller | `cu request -List -All`, `cu request -Deny -RequestId $id` |
| Inspect or revoke an individual grant | `cu elevate -Status -Context editor`, `cu elevate -Release -Context editor` |
| Revoke all runtime grants or separately shut down the helper as controller | `cu elevate -Release -All`, `cu elevate -Shutdown` |

By default the caller that starts the Manager with `start`, `windows` or `acquire` receives control. Diagnostics never receive it automatically. `cu request -Type Control` and `cu control -Acquire` use the same request. For a `pending` request using `twoStep`, review its scope and use `cu request -Confirm -RequestId $id` from the original caller. A busy or recently active controller causes `CONTROL_BUSY`. Idle time makes takeover possible. The current lease continues until someone takes over, releases it or it expires.

## Elevate a window session

Verify the bound window first. State the target, duration and allowed operations before requesting access. For example, “VS Code is running as administrator. May I read the controls and switch the search sidebar in this test window for five minutes, for up to ten operations?” This example assumes a dedicated window already bound with `cu acquire -Context editor ...`.

```powershell
$r = cu elevate -Context editor -Abilities read,input -DurationSeconds 300 -MaxOperations 10 -Reason 'Inspect the test sidebar'
$r
```

Review the request, then run the next block from the same caller. Only confirm a `pending` request. In `direct` mode the initial result may already be `active`.

```powershell
if ($r.state -eq 'pending' -and $r.confirmation -eq 'dialog') {
    cu gui -RequestId $r.requestId
    # Run the next query after approval in the panel.
    $r = cu request -Status -RequestId $r.requestId
} elseif ($r.state -eq 'pending') {
    $r = cu request -Confirm -RequestId $r.requestId -ErrorAction Stop
}
if ($r.state -eq 'active') {
    try {
        cu tree -Context editor -Refresh
        cu elevate -Status -Context editor
    } finally {
        cu elevate -Release -Context editor
    }
}
```

- `cu request -Type Elevation -Context editor` and `cu elevate -Context editor` are equivalent. For a new session use `cu acquire -Elevated -Pid $targetPid -Context editor` and inspect `.elevation`. Failed or cancelled activation leaves the ordinary session intact. Finish with `cu release -Context editor`.
- `read` is the default. `input` allows keyboard, pointer and control actions. `window` allows activation, minimize, maximize, restore, move, resize and close requests. Foreground and confirmation requirements still apply. The elevated channel blocks `launch`, scripts and arbitrary RPCs. Consider what the target app can do with injected input.
- Switching verifies a unique native window identity. Obtain fresh screenshots and element references afterwards. Revocation clears protected snapshots and pages. The Manager checks the batch budget in advance and counts logical steps sent for execution. Internal checks, cache reads and skipped steps are free. An input with unknown delivery still counts. Check the effect before acting again.
- `cu start -Elevated` starts a dedicated single executor from an offline Manager. Only the starter can use it. An existing ordinary instance returns `NORMAL_INSTANCE_RUNNING`. Use session elevation there. To return a dedicated instance or an externally elevated Manager to ordinary privileges, release sessions, stop it and restart in an ordinary shell.
- TypeScript exposes `client.control()`, `client.authorization("confirm", { requestId })`, `session.elevate({ abilities: ["read"] })` and `session.releaseElevation()`. Credentials stay with the client instance.

## Policies and requirements

Use a trusted local checkout. Elevation requires the .NET Framework 4.x C# compiler on Windows x64. TCM verifies the launcher and stop listener sources and the pinned TC executable and compiles a temporary launcher. Windows handles UAC. The launcher checks the child process and the loopback listener. In `cu status`, `elevation` describes the elevated helper. In dual mode `backend` describes ordinary TC. A medium-integrity Manager may still report the target token as `unknown` while the high-integrity executor can operate its controls. The [stop shortcut](operations.md#elevated-windows-and-the-stop-shortcut) can use the approved host to verify foreground integrity for coverage reporting only.

Override [defaults](../../config/default.json) in `config/user.local.json` and restart the Manager.

- `management.enabled` and `autoAssign` control delegation and automatic assignment. `takeoverIdleSeconds` defaults to 1800. Zero disables idle takeover. `lifetime` accepts `manager`, `session` or `timed`. Timed leases use `durationSeconds` and `renewal` modes `manual`, `management` or `activity`. Failures and automatic polling do not renew the lease.
- `requests.timeoutSeconds` defaults to 120. `auto` uses `dialog` when GUI is enabled in configuration and `twoStep` otherwise. `dialog` requires [panel approval](operations.md#panel). Run `cu gui -RequestId $id` to bring it back. `direct` still honors authorization policy and UAC. A caller can invoke both steps, so a confirmation command alone cannot prove human consent.
- `elevation.enabled`, `allowAtStartup` and `allowAtRuntime` govern availability. `elevateOnStartup` defaults to false. Enable it to request elevation when an explicit `cu start` creates the Manager. The default `port` of zero selects a local port automatically.
- The default `timed` lifetime stops the helper after 300 idle seconds or 1800 seconds total. `manager` keeps it until explicitly shut down or the Manager exits. `reuse` defaults to `session` and also supports `owner` and `manager`. A reused helper still requires a separate task grant. An incompatible scope returns `ELEVATION_SCOPE_BUSY`.
