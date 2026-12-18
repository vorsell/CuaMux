# Tray, pause and queue

[Home](../../README.md#english) · [Management and elevation](permissions.md) · [中文](../cn/operations.md)

[Panel](#panel) · [Pause and emergency stop](#pause-and-emergency-stop) · [Queue](#queue) · [Shutdown timers](#shutdown-timers)

## Panel

Run `cu gui` to show the panel. Repeated calls reuse the window. Opening the panel alone starts neither TC nor a UAC prompt. The optional panel and hotkey helper compile on demand using the x64 .NET Framework 4.x compiler on Windows. Both are off by default.

| Task | Command |
| --- | --- |
| Override display for a new instance with `off`, `tray` or `window` | `cu start -Gui tray` or `cu restart -Gui window` |
| Open a page or locate a request | `cu gui -Page Sessions`, `cu gui -Page Permissions`, `cu gui -Page Settings`, `cu gui -RequestId $id` |
| Show, hide to tray, restart or exit just the panel | `cu gui -Show`, `cu gui -Hide`, `cu gui -Restart`, `cu gui -Exit` |
| Check the panel, backend and execution state | Run `$s = cu status -Full` and inspect `$s.gui`, `$s.backend` and `$s.execution` |

A repeated `start -Gui` reports the current instance without changing the display. Any ordinary client can show the panel. Hiding, restarting or closing it requires the starter or runtime control. Double-clicking the tray icon also opens the window. Check `visible` and `focused` separately because Windows can decline activation.

Merge the fields you need into `config/user.local.json`. This example enables the tray in English and follows the system theme.

```json
{
  "gui": { "enabled": true, "startupMode": "tray", "language": "en", "theme": "system" }
}
```

- The language button switches between Chinese and English. The Manager remembers your choice across panel restarts. A new Manager uses `language` set to `system`, `zh` or `en`. Edit [the translation table](../../gui/strings.json) and use `cu gui -Restart` to reload. Themes are `system`, `light` and `dark`.
- `startWithManager`, `closeToTray`, `minimizeToTray` and `restartOnCrash` default to true. The default restart budget is three attempts in 60 seconds. Change `restartLimit` and `restartWindowSeconds` to adjust it. Intentional exits do not restart. Session notes, grants, pause state and timers live in the Manager.
- Sessions shows cached AXTree summaries without a fresh capture or lease renewal. Use `cu manage pause -Session $id`, or substitute `resume`, `renew` or `release`. Permissions can delegate read-only, session or runtime control. To restrict it to one session, select that session first. A transfer invalidates the previous holder's credentials.
- `requests.confirmation=auto` selects dialog or two-step confirmation based on the configured `gui.enabled`. Display overrides do not change the policy. A closed panel cannot turn a dialog request into a CLI approval. The original caller retrieves its approved control credential with `cu request -Status -RequestId $id`.
- `gui.selfPolicy` defaults to `deny`, with optional `readOnly` and `allow`. While a confirmation is open TCM blocks new automated input to prevent self-approval. This protection applies to TCM requests only. Other programs sharing the Windows account remain outside this boundary.

## Pause and emergency stop

Runtime controllers can run `cu pause`, `cu resume` and `cu emergency`. The default `afterStep` finishes the current step. Use `cu pause -Policy finish` to finish the current command or batch. `cancelPending` interrupts waits and cancels pending steps. `cu pause -Drain` rejects new work and lets accepted operations finish. Management and diagnostics remain available.

Emergency stop cancels queued work and remaining steps and tries to release held input. An action already sent to TC can still reach the window, including a drag that continues to its endpoint. Manual resume is required by default. Inspect `completed`, `cancelled`, `unknown` and `releaseUnconfirmed` in `(cu status -Full).execution`. Check the real window and key state before repeating an operation with an uncertain outcome.

Enable `emergencyStop.enabled` to listen for the configured `hotkey`, initially `Ctrl+Alt+F10`. You can also set `hotkey` to a single function key such as `F10` (F1–F24 except F12). Release all modifiers to trigger it. Letters and digits still require a modifier. With `consume=true` the helper intercepts the matching trigger key. With `false` the foreground application can receive it. The helper tracks only the trigger and modifier state. It ignores key presses and releases that Windows marks as injected, including TCM input and other software-generated events. Virtual hardware that appears physical cannot be identified this way. Consume mode checks conflicts on startup without holding a permanent OS hotkey registration. Check `(cu status -Full).emergencyStop` for startup or registration errors. Disabling `requireManualResume` reopens admission after cleanup and at least one second, without replay.

In `(cu status -Full).emergencyStop`, `hookReady` means the listener installed its hook. `ready` also requires a compatible integrity level for the current foreground window. It cannot guarantee future delivery. Query again after switching windows. The two levels are shown as `listenerLevel` and `foregroundLevel`.

| `coverage` | Meaning |
| --- | --- |
| `inactive` | Disabled, starting or failed |
| `compatible` | The listener has the same or higher integrity |
| `insufficient` | The foreground window has higher integrity. The shortcut may neither arrive nor be consumed |
| `unknown` | Access could not be verified. This alone does not establish elevation |

For `insufficient` or `unknown`, use Emergency stop in the tray or panel. A runtime controller can also issue `cu emergency`.

#### Elevated windows and the stop shortcut

Listening is off by default. To use the shortcut while an elevated window is in front, merge these settings into `config/user.local.json` and restart the Manager.

```json
{
  "emergencyStop": {
    "enabled": true,
    "hotkey": "Ctrl+F10",
    "followElevation": true
  }
}
```

- `followElevation` defaults to true. The listener starts at the Manager's integrity level. After [session or startup elevation](permissions.md) succeeds, a dedicated thread in the approved host takes over. Listening never requests UAC on its own or grants more actions to a session. Set this option to `false` to keep the listener local.
- Revoking a session can leave the elevated backend running. The listener stays with that host until it exits, then returns to the local helper. A handover can briefly leave the shortcut unavailable. Release the chord and press it again after `hookReady`. TCM waits for the previous hook to exit to avoid overlapping listeners.
- In `(cu status -Full).emergencyStop`, `source` reports the current or starting listener as `local`, `elevated` or `inactive`. Check `switching` during startup and handover, `fallback` for the reason behind an unexpected return to the local helper, and `error` for an active failure.
- When the elevated listener is ready and the Manager cannot verify foreground access, a status query can ask the host to check the current foreground process. It waits up to 100 ms. A mismatch or an inconclusive check leaves coverage `unknown`. The shortcut cannot cover the Windows secure desktop, including UAC prompts displayed there.

## Queue

Commands run synchronously unless explicitly queued. This example assumes a bound `editor` session. Use the same caller and context for later queries.

```powershell
$t = cu info -Context editor -Queue -QueueTtlSeconds 30
cu task -Context editor -Id $t.taskId
cu task -Context editor -List
```

- Cancel with `cu task -Context editor -Id $t.taskId -Cancel`. Only bound desktop operations can queue. `-Save` and `-Paged` are unavailable in this mode. A task ID acknowledges admission. Inspect `state`, `dispatched` and `result` for the outcome.
- `queue.ttlSeconds` limits waiting time to 60 seconds by default and 3600 maximum. Default capacity is 128 tasks globally and 16 per session. Results are retained for up to 300 seconds with an 8 MiB shared budget. Oversized results may be omitted. Expiry, release, revocation or eviction can remove receipts.
- `pause.whilePaused` defaults to `queue` and still requires `-Queue`. Set it to `reject` to disable admission during pause. Normal resume leaves held inputs pending. After reviewing them, use `cu resume -IncludeInput` to allow valid inputs. Resume individually paused sessions first. The Manager rechecks authorization, window identity, geometry and references. Queued clicks reserve the window for the owner without holding its execution lock.

## Shutdown timers

| Condition | Command |
| --- | --- |
| One hour from now | `cu stop -AfterSeconds 3600` |
| One hour without business activity | `cu stop -IdleSeconds 3600` |
| One hour with no sessions | `cu stop -IdleSeconds 3600 -WhenNoSessions` |
| Next local 23:30 | `cu stop -At '23:30'` |
| Inspect or cancel | `(cu status -Full).schedules`, `cu stop -Cancel` |

Add `-Elevated` to target only the elevated executor in dual mode. Each target has one replaceable plan. A deadline can end existing sessions. Plain `cu stop` still refuses a busy service. Timers affect TCM only and leave Windows power settings untouched.

**Risk** Pause, cancellation and emergency stop cannot undo delivered input. Keep human confirmation, backups and recovery options for trades, payments and deletion. Assess your own risk. The [MIT license](../../LICENSE) limits liability to the extent permitted by applicable law.
