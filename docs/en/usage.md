# Everyday use

[Home](../../README.md#english) · [中文](../cn/usage.md)

[Read a window](#read-a-window) · [Sessions across processes](#sessions-across-processes) · [Service lifecycle](#service-lifecycle) · [Select and manage windows](#select-and-manage-windows) · [Screenshots and coordinates](#screenshots-and-coordinates) · [Input and waits](#input-and-waits)

## Read a window

After [setup](setup.md), open one blank Notepad window and leave it unminimized. From the project root, read its state, capture an image in memory and run the [read-only workflow](../../tests/read-only.json). The final release leaves Notepad open.

```powershell
Import-Module ./scripts/cu.psm1
cu windows Notepad
$s = cu acquire Notepad -Context notes -NoProbe -ErrorAction Stop
try {
    cu info -Context notes
    $pic = cu shot -Context notes
    $pic.frame.id
    cu run -Context notes -File ./tests/read-only.json -Summary
} finally {
    cu release -Context notes -Session $s.session | Out-Null
}
```

The remaining examples are independent. For commands that need a bound window, run `$s = cu acquire Notepad` once and finish with `cu release -Session $s.session`. These examples use the default context. Run commands in sequence within a session.

## Sessions across processes

An **Owner** identifies the caller. A **Context** names a task for that owner. The Manager creates a **Session** with at most one target window and a renewable **Lease** lasting 15 minutes by default.

`cu owner` shows the source and a digest. The first specified source wins, in this order.

1. `-Owner` or the `ManagerClient` constructor option `owner`.
2. `TCM_OWNER`.
3. The variable named by `TCM_OWNER_ENV`.
4. `CODEX_THREAD_ID` when available.
5. An identity local to this process.

Use a stable, non-secret, case-sensitive ID of at most 512 characters. Empty or invalid explicit sources fail. Never use the displayed digest as the original ID. Another agent can set `$env:TCM_OWNER_ENV = 'MY_TASK_ID'` if it exports `MY_TASK_ID`.

Context comes from `-Context`, `TCM_CONTEXT` or `default`, in that order. Use 1–100 case-sensitive ASCII letters, digits, underscores or hyphens. Assign separate names such as `notes` and `calc` to separate windows. A second acquisition of an active pair fails with `CONTEXT_IN_USE`.

In the first shell, set a stable owner and acquire a session.

```powershell
Import-Module ./scripts/cu.psm1
$env:TCM_OWNER = 'manual:notes-42'
cu acquire Notepad -Context notes
```

In another shell use the same Windows account, checkout, owner and context while the lease is valid. Resume directly. Releasing from either shell ends that session.

```powershell
Import-Module ./scripts/cu.psm1
$env:TCM_OWNER = 'manual:notes-42'
cu info -Context notes
cu heartbeat -Context notes
cu release -Context notes
```

## Service lifecycle

A running Manager requires control for `cu sessions -All` and `cu history -All`. When a controller exists, only that caller can stop or restart it. Check `cu control -Status`. See [Management and elevation](permissions.md).

| Command | Effect |
|---|---|
| `cu version`, `cu config` | Show the local version or resolved settings. |
| `cu status` | Check service status and cached capabilities without starting it. |
| `cu start` | Wake TC and pin the Manager. See the idle policies below. |
| `cu stop`, `cu restart` | Require an idle service with no sessions. Restart invalidates old references. |
| `cu sessions`, `cu sessions -All` | List this owner's sessions or all sessions. |
| `cu heartbeat` | Renew the current lease. |
| `cu release` | Release the current context. |
| `cu release -All` | Release matching PowerShell credentials held by this owner in this project. Other owners and independent TypeScript clients are unaffected. |

Use `cu acquire -Context notes -LeaseSeconds 3600` for a one-hour lease. Set the duration at acquisition only (1–86400 seconds, default 900). Successful session operations and `cu heartbeat -Context notes` renew it for that duration. The heartbeat returns `leaseSeconds` and `expires` in Unix milliseconds. Status, session lists and history do not renew it.

In `cu status`, `running` indicates Manager availability. During `state=standby` the management API remains online. Check `backend.state` for startup or shutdown in progress. An unbound `acquire` only needs the Manager. Window listing, binding with `acquire` or `target`, `start`, `doctor -Live` and confirmed app launches wake TC on demand. Concurrent callers share one startup result. An unexpected backend exit clears bindings and action references. Check the last input outcome and use `cu target` to bind again.

Set `idleSeconds` (default 60) and `idleAction` in `config/user.local.json`. Window bindings and pending work keep TC active.

| `idleAction` | On idle timeout |
|---|---|
| `auto` (default), `exit` | Exit when unpinned and session-free. Otherwise release TC and retain the Manager. |
| `standby` | Retain the Manager and release idle TC. |
| `keepAlive` | Retain the Manager and any running TC backend. |

`cu start` pins this Manager. Idle TC can still be released. Standby preserves unbound leases and their expiration times. Restarting the Manager invalidates prior credentials.

## Select and manage windows

`cu windows` prints a short list with `*` for the focused window. Use an exact application name, the name without `.exe`, or the full title. If several windows match, inspect the list and choose one of these acquisition methods. Use the ID from TCM for `-WindowId`. Replace the example values with your own.

```powershell
cu windows -Full
cu acquire -WindowId '<window-id>'
cu acquire -Pid 12345
cu acquire -Title '计算器'
cu acquire Notepad -Wait -Timeout 10
```

`-Wait` waits for a missing window. Multiple matches still fail. Alternatively, acquire without a target and use `cu target Notepad` later. Rebinding discards the previous tree and frame references for this session.

Use `(cu info -Diagnostic).diagnostic | ConvertTo-Json -Depth 6` to inspect field sources and differences. TC supplies identity, title, bounds, display and z-order. Verified Win32 state supplies focus and window state. When both sources are available, both must report visibility. `pointerInside` is null without a verified native binding. Samples may differ in time and frame boundaries.

Each command below changes the desktop. Choose only what you need. Restore the window before moving or resizing. These commands use physical outer-window pixels, which can differ from screenshot bounds.

```powershell
cu focus -Foreground
cu restore -Foreground
cu resize 1000 700 -Foreground
cu move-window 100 100 -Foreground
cu maximize -Foreground
cu minimize -Foreground
```

`cu launch $exe -Foreground -ConfirmAction` expects an absolute local executable path. Bind the new window separately. Check unsaved work before `cu close -Foreground -ConfirmAction`. A closed window does not guarantee process exit. `WINDOW_STATE_TIMEOUT` means the request was sent but its outcome remains unconfirmed.

## Screenshots and coordinates

```powershell
$pic = cu shot
$pic.frame.id
$pic.bytes
$saved = cu shot -Save
$saved.path
cu shot -Format png -Save ./captures/
cu shot -Region 100,100,600,400 -MaxDimension 480 -Save ./area.jpg
```

- `cu shot` and `cu shot -Base64` return `frame`, `format`, `bytes` and `image`. PowerShell hides Base64 in its default display. JSON includes the image.
- `-Save` returns `path` instead of `image`. Add `-Base64` for both. With `-Shot`, look under `snapshot`.
- Bare `-Save` uses `screenshotDir/YYYY-MM-DD/HH-mm-ss-fff.jpg` under the project root by default. File extensions follow the encoding. Name collisions get a suffix. Saved files are outside log rotation.
- Explicit relative paths start at the caller's current directory. An existing directory or trailing slash requests automatic naming. Explicit files require an existing parent and must be new. For multiple images, choose a directory.
- `-Region` takes window X, Y, width and height. `-Cursor` requests a visible pointer. `-Format` accepts `jpeg`, `png` or `webp` subject to backend support. Quality ranges from 1 to 100. `-MaxDimension 0` removes the requested size cap.

| Input space | Coordinates |
|---|---|
| `window` | Relative to the window, the default. |
| `screen` | Desktop coordinates that resolve inside the target. |
| `normalized` | 0 to 1 on each axis. The center is `0.5 0.5`. |
| `screenshot` | Image pixels with the matching `-Frame`. |

TCM accounts for crop and scaling. Inspect the saved image first.

```powershell
$pic = cu shot -Region 100,100,600,400 -MaxDimension 480 -Save
$pic.path
```

If the intended point really is at pixel (120, 80), use `cu click 120 80 -Space screenshot -Frame $pic.frame.id`. Only the latest valid session frame is usable, for up to 30 seconds. Recapture after input, rebinding or geometry changes. Check again when page content changes independently.

## Input and waits

Background delivery requires a visible, unminimized window. Some apps ignore input. TCM never escalates to foreground automatically. The following commands modify the window. Use them individually on a disposable blank document after checking coordinates and the insertion point.

```powershell
cu click 0.5 0.5 -Space normalized
cu type 'Hello from TCM'
cu key Enter
cu hotkey Ctrl Z
cu scroll 300 200 -3
cu drag 100 100 300 200 -Duration 500
```

`right`, `middle` and `double` select other click types. Clicks and keys accept `-Ctrl`, `-Alt` and `-Shift`. Scroll arguments are `x y dy [dx]`, in lines from -100 to 100 per direction. Foreground input requires focus. `move` and `hold` require foreground mode. Pair `down/up` and `keydown/keyup` in the same foreground batch.

`drag -Duration` accepts 1 to 3000 milliseconds and defaults to 300. TCM encodes the request as a duration string in seconds. TC controls the actual timing. On Windows with TC 0.19.1, foreground drags over the same distance took about half a second each for requests of 100, 1000 and 3000 ms.

Once TC is running, check `(cu status -Full).compatibility.inputPairs`. The Windows build of TC 0.19.1 we tested explicitly reports that separate press and release events are unavailable. When this field is `false`, TCM rejects `hold`, `keydown/keyup` and `down/up` before running any step in the batch. The error is `UNSUPPORTED` with `feature=inputPairs` and `dispatched=false`. Use `key`, `hotkey`, `click` or `drag` when appropriate. A value of `null` means the capability is unknown.

The first five commands only wait. The last two send one click when ready.

```powershell
cu wait-window -Timeout 10
cu wait-focus -Timeout 5
cu wait-pointer-inside -Timeout 5
cu wait-change -Interval 300 -Timeout 10
cu wait-stable -Interval 300 -Samples 3 -Timeout 10
cu click 300 200 -WaitForPointerInside -WaitTimeout 5
cu click 300 200 -Foreground -WaitForFocus -WaitForPointerInside -WaitTimeout 8
```

`-WaitForFocus` waits for focus. `-WaitForPointerInside` waits for the real pointer anywhere in the unobstructed client area. Neither wait moves it or takes focus. Foreground delivery always requires focus. The two conditions share a default 10-second timeout. If initially unmet, TCM polls every 200 ms and checks stability for 200 ms before validating the target again.

`-Timeout` and `-WaitTimeout` use seconds. `cu wait 500`, `-Delay`, `-Duration` and `-Interval` use milliseconds. The default maximum wait is 300 seconds, subject to the remaining request budget. A timeout with `dispatched: false` will not deliver later. Movement, resizing or minimization during an input wait cancels the operation. Visual waits compare screenshot bytes, so use `-Region` to exclude animation. Add `-Shot -Delay 500 -Save` to capture half a second after an action.

See [control lookup](accessibility.md) and [results](results.md).
