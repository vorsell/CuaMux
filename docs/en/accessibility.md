# Accessibility trees and controls

[Home](../../README.md#english) · [中文](../cn/accessibility.md)

[Identify controls](#identify-controls) · [Capability probes](#capability-probes) · [Read and continue](#read-and-continue) · [Regular expressions](#regular-expressions) · [Snapshot history](#snapshot-history) · [Compare trees](#compare-trees) · [Control bounds](#control-bounds) · [Act on a control](#act-on-a-control)

## Identify controls

The accessibility tree (AXTree) describes roles, names, values, states and relationships exposed by the app. Run `cu windows` first. Replace `计算器` with the exact title on your machine. This inspection only reads controls.

```powershell
Import-Module ./scripts/cu.psm1
cu windows
$s = cu acquire -Title '计算器' -ErrorAction Stop
try {
    $s.accessibility
    $t = cu tree -Refresh
    cu find -Snapshot $t.snapshotId -Role button
    cu find -Snapshot $t.snapshotId -Role static_text
} finally {
    cu release -Session $s.session | Out-Null
}
```

In the tested Simplified Chinese scientific calculator, the tree contained 59 nodes. The digit names included `一` and `二`. Plus and equals were `加` and `等于`. The display was a `static_text` node named `显示为 46`. Even the clear key changed its name after a calculation. Use your local labels in the [README example](../../README.md#english), including the initial zero and display prefix.

For the independent sections below, bind with `$s = cu acquire -Title '计算器'` and release with `cu release -Session $s.session` when finished. Substitute local labels and real IDs throughout.

## Capability probes

Window bindings from `cu acquire` and `cu target` include an `accessibility` summary. The default asynchronous probe waits up to 200 ms before returning. If you see `pending`, you can take a screenshot immediately. Check again with `cu info` under the same Owner and Context. This command reads the current status without triggering a new probe. The terminal does not refresh automatically.

```powershell
$s = cu acquire -Title 'Calculator' -Context demo -ProbeMode async -ErrorAction Stop
try {
    $s.accessibility
    (cu info -Context demo -Diagnostic).accessibility
} finally {
    cu release -Context demo -Session $s.session | Out-Null
}
```

| Option | Behavior |
|---|---|
| `-ProbeMode async` | Default. Set `probeWaitMs` to 0 for immediate return. The background budget `asyncProbeTimeoutMs` defaults to 8000 ms. |
| `-ProbeMode sync` | Wait for the result. The default `probeTimeoutMs` is 1500 ms. If this is the first actual GetTree for the backend, `firstProbeTimeoutMs` replaces it with 3000 ms total. An asynchronous probe or full capture can also consume that first call. |
| `-ProbeMode off` or `-NoProbe` | Skip new probes. Existing summaries, pending status and explicit tree reads remain available. |
| `cu info -ForceProbe -ProbeTimeoutMs 5000` | Recheck synchronously, bypassing cached summaries. Also available on binding. Choose only one of `-ForceProbe`, `-NoProbe` and `-ProbeMode`. |

Set the default under `accessibility.probeMode` in [local configuration](setup.md#local-configuration). Override the probe budget with `-ProbeTimeoutMs` (100–60000 ms). This leaves the asynchronous return delay unchanged. RPC calls are capped by `rpcSeconds`. Synchronous waits also respect the request deadline. A busy window or unsupported backend can prevent a new probe.

Only sessions sharing a window ID, epoch and PID share summaries. Nodes and snapshot IDs stay local to each session. A current actionable snapshot takes precedence over a cached summary. Concurrent requests share a pending read. A full capture waits for the lightweight probe to finish before requesting its own snapshot. Background probes release the window lock after launch. Late summaries are discarded when no session remains on the window after release or rebinding.

`source` can be `probe`, `snapshot`, `cache`, `shared`, `skipped` or `backend`. Compare the read duration `elapsedMs` with this caller’s `waitedMs`. When recorded, `cu info -Diagnostic` also returns `firstGetTree`, `timeoutMs`, `rpcMs` (SDK call and response decoding) and `parseMs` (TCM snapshot processing and indexing). The `getTree` audit event excludes control text.

`coverage` describes only the captured portion. Values are `window` for the title bar and its descendants, `content` for readable content, `interactive` for likely interactive content, `none` for an empty tree and `unknown` for insufficient evidence. Check `titleBarNodes`, `contentNodes`, `interactiveContentNodes` and `sourceTruncated` before deciding on a full read. Title-bar-only results are `limited`. Custom controls there remain searchable and actionable. An `available` summary does not guarantee access to web content. Temporary results such as `limited` or `timeout` are cached for 30 seconds.

Coverage considers window geometry, control attributes and title-bar ancestry for detached caption buttons. If a lightweight probe sees only the title bar, use `cu tree` to check the full capture.

Use `cu windows -Privilege` for optional integrity checks. `acquire`, `target` and `info` return `privilege`, including when binding with `-NoProbe`. The fields `manager`, `executor` and `target` identify the Manager, TC process and target. A `lower` relation means the executor has a lower integrity level than the target. If Windows denies the query, expect `unknown` and `access_denied`. Use `cu info -Diagnostic` for available integrity values, process creation times and the failure stage. An unknown result cannot establish elevation.

**A forced probe revokes previous control actions on that window.** Check `invalidatedActionableSnapshots` even after a timeout. Old trees remain readable. Rebinding discards the calling session’s own trees even with `-NoProbe`.

## Read and continue

```powershell
$t = cu tree -Refresh
$hit = cu find -Snapshot $t.snapshotId -Role button -Name '加' -Exact -Path
if ($hit.matches -eq 1) {
    $id = $hit.nodes[0].id
    cu element -Snapshot $t.snapshotId -Id $id -Path
    cu tree -Snapshot $t.snapshotId -Node $id -Depth 3
}
```

| Command | Purpose |
|---|---|
| `cu tree -Depth 5 -MaxNodes 150 -MaxChildren 50` | Set relative depth, total rows and children per parent. `-Raw` turns off anonymous single-child container folding while retaining budgets. |
| `cu tree -Node 10 -Offset 50 -Count 50 -Snapshot $t.snapshotId` | Read children 51–100 of node 10. Omit `-Node` for top-level continuation. |
| `cu find -Name 'Settings' -Value 'On' -Exact -Node 10` | Match both fields in a subtree. Without a node, search the entire captured tree regardless of display depth. |
| `cu find -Interactive -Path -Count 20` | Find likely interactive controls with their original ID paths. Keep the filters and snapshot when supplying `nextOffset`. |
| `cu element -Id 35 -Text -Field value -Offset 500 -Count 500` | Read a range in Unicode code points. Default field priority is value, name, then description. |

Offsets start at zero. Use the original `-Snapshot` to continue. `rawDepth` comes from TC, `displayDepth` accounts for folding and `relativeDepth` starts at the selected root.

- `outputTruncated` concerns display limits. `continuations` gives a parent, offset, remaining count and reason. For clipped fields such as `nameLength`, use `element -Text`.
- `sourceTruncated` concerns capture. A null value indicates unknown coverage and `searchComplete` is false. Paging cannot recover uncaptured controls. A virtual list may expose only loaded rows.
- When the UI changes independently, use `cu tree -Refresh` or `cu find -Refresh`. Check for private text before sharing.
- Override `accessibility` in `config/user.local.json` and restart the idle service. Defaults are depth 5 and 30 nodes for probes, depth 20 and 2,000 nodes for full captures. Each field previews 200 characters and the compact tree JSON budget is 12,000 characters.

## Regular expressions

```powershell
cu find -Regex -Name '^(加|等于)$' -Role button
cu find -Regex -Value '\d+%' -Count 10
cu find -Name 'README' -CaseSensitive -Exact
```

Use a JavaScript pattern without delimiters or flags. Supply `-Name`, `-Value` or both. Both must match when supplied. `-Exact` and `-Regex` conflict. Literal substring, exact and regex matching ignore case unless `-CaseSensitive` is present. Role and state filters retain their own rules. Matching uses the full captured fields after password-value masking.

Patterns default to 512 UTF-16 code units and a 500 ms worker timeout. Invalid and oversized patterns return `INVALID_REGEX` and `REGEX_TOO_LONG`. A timed-out worker is terminated with `REGEX_TIMEOUT` and recreated on demand.

## Snapshot history

The following example drops the newer tree and searches the older one. Only run the final clear if you want to discard every tree in this session.

```powershell
$a = cu tree -Refresh
$b = cu tree -Refresh
cu snapshot
cu snapshot -Drop $b.snapshotId
cu find -Snapshot $a.snapshotId -Name '加'
cu snapshot -Clear
```

- `cu snapshot` lists session metadata in recent-use order. `current` identifies the latest capture. `actionable` indicates eligibility for input. Listing does not extend expiry. Removing the current entry never promotes an older one.
- Each session holds up to five snapshots by default. The current entry is protected from other sessions' capacity evictions. TCM evicts least recently used history under session and global limits, protecting an in-use baseline. It may replace the caller's unused current entry. If this still cannot free enough room, it returns `SNAPSHOT_CACHE_FULL`.
- The default estimates are 4 MiB per snapshot and 64 MiB globally, independent of [text results](results.md). All snapshots expire after 300 idle seconds by default. Heartbeats do not renew them. Rebinding, release, lease expiry, target loss and service exit also clear relevant snapshots. Capability probes use no snapshot slots.
- Pass the complete `snapshotId`. An expired, dropped, foreign or previous-instance reference returns `STALE_SNAPSHOT`. Node IDs belong to one snapshot. Historical snapshots are read-only.

## Compare trees

```powershell
$base = cu tree -Refresh
# After the UI changes, capture once and read the first page.
$d = cu diff -From $base.snapshotId -Count 20 -Path
$d
if ($null -ne $d.PSObject.Properties['nextOffset']) {
    cu diff -From $d.fromSnapshotId -Snapshot $d.snapshotId -Path -Offset $d.nextOffset -Count 20
}
cu diff -From $d.fromSnapshotId -Snapshot $d.snapshotId -Summary
```

`cu diff` captures a new tree against the current baseline. Missing baselines produce `DIFF_BASELINE_MISSING`. Set `-From` to choose a cached baseline. With both IDs, the comparison uses only cached data. Continue with the same two IDs and the same `-Node`, `-Bounds` and `-Path` options. Node IDs refer to the baseline. `-Summary` returns counts and coverage. Bounds comparisons are optional.

TCM reports `added`, `removed`, `changed` and `ambiguous`. It infers matches from roles, names, parents, neighbors and positions. When coverage is missing, `reason=coverage` and `candidate` identify possible additions or removals. `comparisonComplete` requires two explicitly complete captures and no ambiguous matches. Only `nextOffset` indicates another page. Confirm the current control independently before acting.

## Control bounds

```powershell
$tree = cu tree -Refresh -Bounds
$hits = cu find -Role button -Snapshot $tree.snapshotId -Space window
if ($hits.matches) {
    $id = $hits.nodes[0].id
    $hits.nodes[0].bounds
    $pic = cu shot -MaxDimension 640
    $detail = cu element -Id $id -Snapshot $tree.snapshotId -Space screenshot -Frame $pic.frame.id
    $detail.element.bounds
}
```

`-Bounds` adds screen coordinates to trees and searches. `cu element` includes them by default. Choose `-Space window` for window-relative coordinates or `-Space screenshot -Frame ...` to clip and scale to the current image. The `bounds` object contains `x`, `y`, `width` and `height`, or is null if unavailable or outside the image.

Bounds consume output budget and describe the captured layout. They do not guarantee visibility. After `WINDOW_CHANGED` or `STALE_SNAPSHOT`, capture again. See [screenshots and coordinates](usage.md#screenshots-and-coordinates).

## Act on a control

This example presses one digit and checks the display.

```powershell
$hit = cu find -Refresh -Role button -Name '一' -Exact
if ($hit.matches -eq 1) {
    cu click -Snapshot $hit.snapshotId -Id $hit.nodes[0].id
    cu find -Refresh -Role static_text -Name '显示为'
}
```

Use the snapshot and ID from a single unique match. `cu set -Snapshot $hit.snapshotId -Id $hit.nodes[0].id -Value 'example'` is for an editable control. An empty value requests clearing the field. Both actions default to background delivery. Foreground delivery requires focus.

Input invalidates earlier action references. Look up the next control again. A receipt with `verified: false` still requires a fresh observation. On failure or timeout, inspect state before considering another action. TCM never falls back to a coordinate click. Avoid embedding dynamic IDs in reusable workflows. The reserved `scroll-into-view` action currently returns `UNSUPPORTED`.
