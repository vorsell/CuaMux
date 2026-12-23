# Start, select a window and reconnect

[Guides](../Index.md) · [简体中文](../Cn/Usage.md)

## First run

Use a non-elevated PowerShell 7 session on Windows x64. [Build Release](../../README.md#build-from-source) and [configure the desktop Driver](../Driver.md#english). Run examples from the repository root.

```powershell
Import-Module ./Scripts/Cu.psm1
Get-Command cu -All
Invoke-CuaMux version
Invoke-CuaMux start -Gui off
Invoke-CuaMux wake
Invoke-CuaMux status
```

If another module owns `cu`, substitute `Invoke-CuaMux` in the examples. `cu help` and `cu version` are local. `start` keeps the Manager running. `wake` starts its executor and requires runtime management rights. `-Gui off` controls panel startup only.

Check `online=True`, `simulated=False`, `executorReady=True` and `driverReady=True` in `status`. Without a configured Driver, the default simulated executor exercises the protocol without controlling desktop windows.

## Bind an existing standard window

Open a disposable blank window. Match its exact title and PID from the listing. If multiple windows match, select one directly by ID. This example only inspects the target.

```powershell
cu windows | Select-Object id, title, @{n='PID';e={$_.details.pid}}, @{n='Privilege';e={$_.details.privilege}}
$title = Read-Host 'Exact window title'
$targetPid = [int](Read-Host 'Window PID')
$w = cu waitWindow -Title $title -ProcessId $targetPid -TimeoutMs 5000
$s = cu acquire -WindowId $w.id -ProcessId $targetPid -ProbeMode off
cu info | Select-Object session, target, details, accessibility
```

- `windows` lists available windows. `cu windows editor` matches part of a title, an application name or a window ID. `-Title` requires an exact title. Large lists can use [automatic paging](Results.md).
- `waitWindow` waits for one non-minimized match by default. Ambiguity fails. Use `-AllowMinimized` once or change `wait.requireNotMinimized`. For a bound window, `cu waitWindow -Session $s.session -Visible` waits for overlap with any screen. Other windows may still cover it. Focus is independent. Bind with `cu acquire -WindowId $w.id`.
- In `info`, `target` identifies the window and `session` identifies the binding. Check `details.pid`, `privilege`, `bounds`, `state` and `focused` before [capturing or sending input](Input.md). Finish with `cu release -Session $s.session`. This leaves the application open.

## Identity and multiple windows

| Goal | Command and effect |
| --- | --- |
| Identify the caller | `cu owner` reports the source and digest. Priority is `-Owner`, `CUAMUX_OWNER`, `CODEX_THREAD_ID`, then the current shell. `-Name` sets a display label. Matching labels confer no credentials |
| Use several targets | Each identity has one binding or reservation per `-Context`. The default is `default`. For a second window use `cu acquire -WindowId $otherId -Context second` and repeat `-Context second` on subsequent calls |
| List or renew | `cu sessions` lists your bindings and reservations. `-All` requires read access. `cu heartbeat` renews the current lease, initially 900 seconds by default. `cu heartbeat -LeaseSeconds 900` also sets its length, from 1 to 86400 seconds |
| Reserve an ID | In a free context, use `$r = cu reserve` then `cu bind -Session $r.session -WindowId $w.id`. The session ID stays the same |
| Replace a binding | `cu rebind -Session $s.session -WindowId $otherId -ConfirmAction` requires no queued or running work. Use the new session ID. Old frames, control references and exported identities expire |
| Release | `cu release` ends the current binding or reservation. `cu release -All` releases your own bindings and reservations in all contexts |

### Hand off to another PowerShell process

On Windows, `identity.resumeMode` defaults to `automatic`. In a new PowerShell process, import the module and run `cu info` first with the original owner and context. The module checks a DPAPI-protected record in `Results/Identities` for this login session. `-NoResume` skips the lookup. Use `manual` for an explicit handoff. In `shared` mode, `cu info -Shared -Session $s.session` creates a separate ordinary binding for the same owner and context without inheriting grants.

A handoff rotates the credential and invalidates the previous client. `identity.revokePrivilegedOnResume` defaults to true. Turning it off preserves only grants that remain valid. Opening a pipe per command does not trigger a handoff. For a manual transfer, export to a new file from the original process.

```powershell
$file = Join-Path $env:TEMP "cuamux-$([guid]::NewGuid()).identity"
cu identity -ExportTo $file
```

In the second process import the same module, set `$file` to the same path and call `cu info -IdentityFile $file`. Repeat the flag on supported calls, such as `cu shot -IdentityFile $file`. The file is bound to the original Manager instance, identity, context and session. Windows DPAPI protects it for the current user. Share only with trusted processes, delete it after use and keep it out of logs and source control. After a Manager restart, use `cu start -Reset` and bind again.

Each export can be redeemed by one new process. Export again for another handoff. Another process under the same OS user may be able to read it. An owner label or a conversation name alone cannot authenticate a caller.

## Change window state or launch an application

- `cu activate` attempts to focus the bound window. Verify `(cu info).details.focused`. Use `cu minimize`, `cu maximize` or `cu restore` to change its state.
- `cu moveWindow -X 80 -Y 60` moves the window. `cu resize -Width 960 -Height 720` changes its size. Use `movePointer` for the pointer. PowerShell rejects the ambiguous name `move`.
- `cu close` defaults to [two-step approval](Permissions.md#action-approval). Supply `-WindowId $s.target -ProcessId $s.details.pid` both times. The application may prompt to save or decline. Use `cu release` to end just the binding.
- Launch requires a running standard Manager, a real executor and runtime management rights. Register a fixed alias in `Config/Applications.local.json`, for example `{"editor":{"file":"D:/Apps/Editor.exe","arguments":[]}}` with the actual local executable.

```powershell
cu launch editor -ConfirmAction -TimeoutMs 15000
```

`launch` waits for a standard window belonging to the new PID. You may add `-Title`. Bind separately with `acquire`. If error details contain `started=true`, check the PID and window before attempting another launch.
