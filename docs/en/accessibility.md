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

Binding with `cu acquire` or `cu target` returns an `accessibility` summary. By default TCM tries the cached app and window-class summary, a usable snapshot for the same window, or an in-progress capture before making a small read. Only the summary is shared across sessions. Window enumeration, acquisition without a target and ordinary `cu info` do not call GetTree.

- `-NoProbe` on acquire or target prevents a new probe. Cached information may still be returned. Explicit reads still work.
- `-ForceProbe` on acquire, target or info requests a new probe. It conflicts with `-NoProbe`. The legacy `cu info -ProbeTree` is equivalent. A busy window or an unsupported backend can prevent the read.
- `accessibility.source` can be `probe`, `cache`, `snapshot`, `shared`, `skipped` or `backend`. An `available` result means some useful controls were accessible. Web content may still be missing. Temporary results such as `limited` or `timeout` can be checked again. A failed probe does not block binding or screenshots.

**A fresh GetTree request revokes earlier control actions on that window across sessions.** Check `invalidatedActionableSnapshots` even after a timeout. Old trees remain readable. Rebinding discards the calling session's own trees even with `-NoProbe`.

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
- Override `accessibility` in `config/user.local.json` and restart the idle service. Defaults are 1,500 ms, depth 5 and 30 nodes for probes, depth 20 and 2,000 nodes for full captures. Each field previews 200 characters and the compact tree JSON budget is 12,000 characters.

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
