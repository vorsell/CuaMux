# Manager, services and stopping work

[Guides](../Index.md) · [简体中文](../Cn/Operations.md)

The **Manager** owns identities, sessions, queues and grants. **Services** execute desktop operations. The **panel** hosts the tray icon and controls the Manager. For closing a target app, see [window operations](Usage.md).

## Switch panels

Windows builds select Qt by default. The startup mode defaults to `off`. Use `cu start -Gui window` to open the panel or `cu gui show` with an existing Manager. Save drafts, check for active work and exit the Manager before changing editions. Run [Build.ps1](../../Scripts/Build.ps1) from the repository root.

| Goal | Command |
| --- | --- |
| Build the default panel | Set `Qt6_ROOT` and run `./Scripts/Build.ps1` in an x64 developer PowerShell 7 session, or pass `-QtRoot` pointing to the directory containing `lib/cmake/Qt6`. In a regular shell, also pass `-BuildTools` and `-Kits` for the MSVC installation and Windows Kits/10 roots |
| Restore WinForms | Run `./Scripts/Build.ps1 -Panel WinForms` without the Qt toolchain |
| Test managed projects alone | Run `./Scripts/Test-Offline.ps1`. Like a standalone `dotnet build`, this leaves the installed panel unchanged |

After a successful build the Manager starts the panel from `Results/bin/CuaMux.Panel/release`. The preceding output is kept in a sibling `previous-*` directory. Configuration survives the switch. Bind sessions again after restarting. If `cu gui status` reports `PANEL_MISSING`, rebuild the complete edition. Keep the two editions, external Qt plugins and test programs separate.

## Check status first

```powershell
cu status | Select-Object online, simulated, executorReady, driverReady, sessions, active, queued, paused, stopped
cu doctor
cu gui status
```

These checks also work offline. `cu doctor -Live` may wake an existing Manager's executor and check the window catalog. It requires [runtime management rights](Permissions.md). `online` indicates a running Manager. For actual desktop access also check `simulated=False` and `driverReady=True`.

| Goal | Command and effect |
| --- | --- |
| Start the Manager | `cu start -Gui off` starts without a panel or tray. Use `tray` for a tray icon or `window` for a visible panel |
| Open the panel | `cu gui show` can load it later. `cu gui requests` opens pending requests. `cu gui view` requires GUI rights and returns scoped sessions and requests only |
| Hide or reopen | `cu gui hide` puts the panel in the tray. Double-click its icon to reopen. Minimize keeps a taskbar entry. Closing the window hides it in the tray |
| Manage the panel process | `cu gui restart` restarts the panel. `cu gui exit` closes the panel and tray. The Manager, bindings and queue remain |
| Retire or wake services | `cu standby` retires the standard executor when free of bindings, reservations and other work. It returns `BUSY` when occupied. `cu wake` wakes the service. Manager identity is preserved |

The default idle policy is `auto`. An explicitly started Manager or one with a panel can stay resident while its standard executor retires after 60 idle seconds by default. An on-demand Manager may also exit when idle with no sessions or other work.

## Multiple callers on one window

A session runs jobs serially. Different sessions can bind the same window. Batches other than pure captures are mutually exclusive on that window. Foreground input also shares a global lock. Another session can capture concurrently, but its image may be view-only.

After a dispatched write, the Manager reserves that window for the identity for another five seconds by default. Other identities submitting writes, `tree` or `probe` during this period can receive `CHAIN_BUSY` even with `-Queue`. Check the target and references again after the reservation ends. The execution lock does not span batches.

## Pause, stop and resume

- Use `cu pause -Mine` and `cu resume -Mine` across your own contexts. `-Session $s.session` targets your binding or a session you manage. `cu pause` or `cu pause -All` requires runtime control. Lifting a personal pause leaves management and global holds in place. `-Pending hold` retains the queue by default. `reject` blocks submissions, `cancel` cancels the backlog, and `drain` allows existing jobs to finish while refusing new work. Timeouts continue.
- Default `-InFlight step` stops after the current step. `finish` lets already running batches finish. `cancel` requests cancellation. `finish` leaves pending jobs queued. Emergency stop and revocation take precedence.
- `cu resume` resumes normal scheduling. Verify held input before explicitly releasing it with `cu resume -IncludeInput`. Use the same `-Session` for a session pause. Inspect [`tasks` and `history`](Results.md) first.
- `cu clearQueue` cancels your waiting jobs by default. Use `-Session` or `-All` for authorized scopes. `cancelled`, `inFlight` and `submitted` report cancelled jobs, active jobs and steps dispatched by those jobs.
- `cu emergency` blocks further dispatch and requests cancellation. Earlier input can still take effect. Grants are retained by default and continue to expire. Verify the target, `(cu status).stop` and `(cu status).execution`. A caller with resume rights can reset a client stop with `cu resume -Epoch (cu status).epoch`. Physical and panel stops require user confirmation in the panel by default.

The listener is disabled by default. Its preset chord is Ctrl+F10. After enabling it check readiness and coverage in `(cu status).emergencyStop`. `consume=false` passes the trigger through to the foreground app. Events Windows marks as injected do not trigger the stop. Avoid relying on the hotkey on secure desktops or with insufficient coverage.

## Stop or restart the entire Manager

`cu stop` requires runtime control. It excludes your own work by default, waits for other callers' queued, paused, running and pending approval jobs, and continues accepting tasks. Shutdown starts as soon as no blockers remain. The following flags apply to one plan only.

- `-IncludeSelf` includes your jobs. `-NoWaitForOthers` excludes other callers.
- `-RejectNewTasks` returns `SHUTDOWN_PENDING` and a plan ID to new submitters. Status, approval, release and cancellation remain available.
- `cu stop -Now` requests immediate shutdown and may interrupt other sessions. `cu stop -Cancel` cancels a pending plan. `(cu status).shutdownPlan` reports the ID, scope and blockers. Planned and immediate shutdown can have different [approval rules](Permissions.md#action-approval).

The following conditions apply alongside the selected scope.

| When | Command |
| --- | --- |
| In one hour | `cu stop -AfterSeconds 3600` |
| At a future time | `cu stop -At (Get-Date).AddHours(1)`. Past times are rejected |
| After an idle hour | `cu stop -IdleSeconds 3600`. Bindings may still exist during idle time |
| Wait for scoped sessions and reservations | `cu stop -WhenNoSessions`. Add `-IncludeSelf` to include your own bindings and reservations |
| Inspect or cancel | Look at `shutdownAt`, `whenNoSessions` and `idleDeadline` in `cu status`. Cancel with `cu stop -Cancel` |

`cu restart -Epoch (cu status).epoch -ConfirmAction` checks the current epoch and busy state before restarting the Manager. The new instance inherits no identity, session, task, schedule or grant. Reconnect with `cu start -Reset` and select the target again.

## When settings take effect

**Apply** changes supported settings for this run only. **Save** writes `Config/Manager.local.json`. `cu reload` requires runtime management. Group-based grants also require Apply for each mutable field that differs from the running value. A change to a protected runtime field blocks the entire reload. `restartRequired` flags outstanding changes. `cu config` displays effective values and sources with sensitive paths hidden.

Each tab keeps a draft and displays its change count. Apply, Save and Refresh affect the current draft. Permission groups have a separate save and impact preview. See [settings and groups](Permissions.md#settings-and-groups) for delegated access.

Release the hotkey before changing it at runtime. Lease defaults affect new sessions. Driver and log paths require a Manager restart. Logs default to an instance subdirectory under `Logs/`. Screenshots use `Screenshots/` separately. Both directories support absolute paths and paths relative to the project root.
