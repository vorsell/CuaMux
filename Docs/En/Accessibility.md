# Inspect, find and operate controls

[Guides](../Index.md) · [简体中文](../Cn/Accessibility.md)

An AXTree contains controls an application exposes through accessibility APIs. It might include buttons, fields and lists, or only the window frame. [Bind the window](Usage.md) first.

| Goal | Command | Reads the live tree? |
| --- | --- | --- |
| Check the probe | `accessibility` in `cu info` | No. Window metadata may refresh |
| Probe again | `cu probe` | Yes. Older control references for the window may expire |
| Capture and retain a tree | `cu tree` | Yes. Returns `snapshot` and the first `tree.nodes` |
| Browse, search, inspect or compare | `snapshot`, `find`, `element`, `diff` | Cached data only |

Standard bindings default to `-ProbeMode async` with up to 200 ms of initial waiting. `pending` means the probe is still running. `sync` waits within the budget and `off` skips automatic probing. Results can be reused for a window. `limited` means little content is available. `available` does not guarantee access to every control.

## Keep a fixed snapshot

```powershell
$t = cu tree -Count 30
$t.tree | Select-Object total, complete, actionable, nextOffset
$buttons = cu find -Snapshot $t.snapshot -Role button -Count 10
$buttons.nodes | Select-Object id, role, name, automationId, actions
```

`total` counts captured nodes and `matches` counts all matches. `nodes` contains only this page. The default page has 80 items, with a normal maximum of 150 and a separate output size limit. `complete` describes upstream collection. Reaching the last page cannot recover missing controls.

- Continue with `cu snapshot -Id $t.snapshot -Offset $t.tree.nextOffset -Count 30` only when `nextOffset` has a value. For a filtered query, keep the same snapshot and filters and use that query's `nextOffset`.
- `cu snapshot -Id $t.snapshot -Node $parent -Depth 0 -MaxChildren 20` shows direct children. `-MaxChildren` limits children per parent on this page. `find -Node` includes the specified root in its subtree search.
- `cu snapshots` lists retained trees. `cu dropSnapshot -Id $old` deletes one and `cu clearSnapshots` clears history. Add `-IncludeCurrent` to remove the current one. Defaults are 5 per binding and 64 MiB shared, with least recently used history evicted first. Old snapshots expire after 300 idle seconds. The current snapshot is protected from eviction but can lose its ability to drive input.

## Verify a unique match

Replace `Preview` with the actual name. This example only reads details.

```powershell
$hit = cu find -Snapshot $t.snapshot -Role button -ExactName 'Preview' -States enabled -Interactive $true
if ($hit.matches -eq 1) {
    $id = $hit.nodes[0].id
    cu element -Snapshot $t.snapshot -Element $id
}
```

- Combine `-Role`, `-ExactName`, `-ExactValue`, `-AutomationId`, `-Interactive $true`, `-Actions set_value,text` and `-States enabled,focused`. All listed actions and states must match. `-Name` sets the caller's display name.
- `cu find -Search 'save'` searches names and values in the current snapshot. `cu find -Field actions -Search '^tog' -Regex` matches each action with a .NET regular expression. Fields are `name`, `value`, `automationId` and `actions`. Add `-CaseSensitive` to match case.
- `cu element -Snapshot $t.snapshot -Element $id -Field name -Offset 0 -Count 256` reads a name in sections. Use `-Field value` for a value. Offsets here count UTF-16 code units. Follow `nextOffset` to avoid splitting surrogate pairs. `truncated` and `upstreamTruncated` indicate local and upstream clipping respectively. Protected fields withhold their contents.
- Add `-Frame $pic.frame.id` to `snapshot`, `find` or `element` to project intersecting bounds into `screenshot` coordinates. Window geometry must match the frame.

After checking uniqueness, intent and actionability, use `cu click -Snapshot $t.snapshot -Element $id`. For an editable field try `cu setValue -Snapshot $t.snapshot -Element $id -Text 'sample'`. `setValue` uses background delivery and accepts `-WaitForFocus` but rejects `-Foreground`. `type` and `press` also accept the pair. Use `automationId` for discovery. Pass the returned node ID as `-Element`. An action list only states what the application reports.

## Verify changes

Perform one intended action between captures, or let the application change.

```powershell
$new = cu tree
$delta = cu diff -Against $t.snapshot -Snapshot $new.snapshot -Paths
$delta.counts
$delta.changes | Select-Object kind, candidate, matchedBy, geometryOnly, fields
```

`-Against` identifies the baseline and `-Snapshot` the later capture. `-Summary` returns counts only. `-Paths` includes paths. For `changed` entries, `fields` previews old and new values and `geometryOnly` flags changes limited to position or size. CuaMux marks uncertain matches and additions or removals from incomplete captures as `ambiguous`, with a possible interpretation in `candidate`.

Use `cu diff -Against $old -Snapshot $new.snapshot -AgainstNode $oldRoot` to compare one subtree. If the new root cannot be identified reliably, look for `SUBTREE_UNRESOLVED` and supply `-Node $newRoot` explicitly. Each ID belongs to its respective snapshot.

A write, fresh tree or probe on the same window can leave older nodes readable only. To wait for a button, repeat `tree → find` within a fixed timeout using the new snapshot each time. Repeating a cached query cannot observe a later change. If verification fails, [inspect the receipt](Results.md) before considering another click.
