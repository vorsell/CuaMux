# Permissions, approval and elevation

[Guides](../Index.md) · [简体中文](../Cn/Permissions.md)

Start in a non-elevated PowerShell session. The Manager stays at standard privilege. `cu start -Elevated` prestarts the elevated Broker and may prompt the user through Windows UAC. Each target still requires a valid grant.

## Settings and groups

Open **Settings → Groups**. Each table keeps the name visible on the left.

- **Profiles** lists one profile per row and one reusable group per column.
- **Permission groups** lists one group per row. Actions have individual columns. Six settings categories each offer read, apply and save where available. Click a category header or press Ctrl+Enter in a cell to see individual fields. Restart-only settings omit Apply. You can delegate read access to fields marked “User edits only”.

Click or press Space to toggle a cell. A fraction such as `7/16` means this row contains 7 of the 16 permissions in the column. Select the fraction to include the remaining visible entries or the check mark to clear the column for that group. Search filters columns and leaves hidden permissions unchanged. Each permission belongs to at most one group. Double-click a name or press F2 to rename. Review the preview before saving to `Config/PermissionGroups.local.json`. Reductions take effect on commit. Select individual callers to accept expansions.

On the Permissions page, select a caller and grant a profile or individual groups. The Manager expands the selection into individual grants and checks each permission, scope and expiration directly. Retained groups keep their original grants. Uncheck a group to revoke it. If a grant expires or conflicts after preview, review the changes again.

Initial assignment can follow the management settings, stay off or use a custom profile. The global switch and limits on review, emergency stop and resume still apply. After an upgrade, review pending permissions in the batch editor. Use the suggested groups, select a group or disable the permissions. Pending items remain unavailable. The group file changes only when you save.

Read, apply and save are separate capabilities for each field. Delegating read access to a directory or library path exposes its full configured value through `cu settings read`. The following example requires delegated access. Read the version again after a change. On `CONFIG_CHANGED`, check the latest settings before retrying.

```powershell
$settings = cu settings read -Setting desktop.cacheMiB
cu settings apply -Version $settings.version -Changes @{ 'desktop.cacheMiB' = 48 }
```

`apply` changes this run. `save` writes preferences. With panel assistance, `cu assist settings -Setting desktop.cacheMiB` locates a field. `cu assist apply` and `cu assist save` still require field permissions. Assistance grants no review authority, self-grants or direct input to the trusted panel.

## Action approval

Use Settings → Approvals → Edit rules. An individual action in `operationRules` overrides its category, then `requests.operation` provides the fallback. With the default `direct` policy, `close` still requires `twoStep` unless overridden by a window or close rule. A batch uses the strictest applicable policy. `stopNow` inherits `stop` if omitted. Emergency stop bypasses the queue.

On `APPROVAL_REQUIRED` inspect `$_.Exception.Data['detail']` in a PowerShell catch block and follow `next`. For `askUserThenConfirm`, obtain approval for the specific action, call `cu confirm -Id $id` and resubmit the same command with `-Approval $id`. See the [close example](../../Protocol/Examples/ClientApprovedClose.json). `reviewer` waits for a delegate, `dialog` for the user, and `deny` blocks the action. A change of caller, target, action or arguments requires a new approval. Broker authorization remains separate.

## Management, review and execution

| Goal | How access is obtained |
| --- | --- |
| Manage the Manager or sessions | By default the first eligible caller gets runtime management rights. Check `access` in `cu status`. Use `cu relinquish` to give up management rights. `cu takeover` can claim them when policy allows. It returns `CONTROL_BUSY` if the holder cannot be replaced yet |
| Manage sessions only | `cu request -Kind management` requests read and session management rights, optionally scoped with `-Session`. It defaults to two-step confirmation and excludes runtime management |
| Review another caller's requests | `cu request -Kind reviewer` can be scoped to a session. Only the user can grant it through the panel. Reviewers cannot approve their own requests |
| Perform elevated work on a target | `cu request -Kind elevation` binds a grant to the caller, context, session, window, abilities, duration and count. Management and review rights do not grant elevated execution |

## Request read-only access

Use `cu windows` to check the title, PID and privilege. Put the chosen ID in `$windowId`. Use a free context. Here `-Elevated` creates a binding awaiting authorization. This example requests read access only.

```powershell
$w = cu waitWindow -WindowId $windowId -TimeoutMs 5000
$s = cu acquire -WindowId $w.id -Elevated -ProbeMode off
$r = cu request -Kind elevation -Abilities read -DurationSeconds 300 -MaxOperations 10
$r | Select-Object requestId, version, target, abilities, state, next, remainingSeconds
cu requests
```

The default approval deadline is 120 seconds. The default execution grant allows read access for 300 seconds and 10 operations. Omitted fields receive these defaults. TCM 0.4 added no per-grant expiry or count limit when those options were omitted. Check the response when migrating. Approval can narrow the scope.

## Follow the returned next field

| `next` | What to do |
| --- | --- |
| `openPanel` | Default human review. Even after `cu start -Gui off`, use `cu gui requests -Id $r.requestId` to show this request for the user to approve or deny |
| `askUserThenConfirm` | Ask about the target, actions, duration and count. For example, “May I read controls in this elevated VS Code test window up to 10 times over the next five minutes?” Only after approval should the original caller run `cu confirm -Id $r.requestId -Version $r.version`. This records caller confirmation only |
| `waitForReview` | A delegated reviewer can wait with `cu requests -Wait`, inspect an item and run `cu review -Id $item.requestId -Version $item.version`. Add `-Deny` to reject it. Review falls back to the user if the reviewer is unavailable or times out |
| `waitForActivation` | Startup or validation is in progress. Check `cu requests` again without submitting a duplicate |
| `execute` | Verify the actual grant, target and quota before acting. Stop if the request was denied, withdrawn or expired, or the grant became invalid |

Under `direct` policy the first real Broker launch in a Manager instance still needs two-step confirmation. After a successful Broker start, policy can approve later requests directly. Always follow the actual `next` value. Human review reminders are grouped at 10-second intervals by default and suppressed while the panel has focus. Notifications are independent of UAC.

## Check the grant and finish

```powershell
$grant = cu requests | Where-Object requestId -eq $r.requestId
$binding = cu info
if ($grant.next -eq 'execute' -and $grant.session -eq $binding.session -and
    $grant.requestId -eq $binding.grantId -and $binding.remaining -gt 0 -and
    $grant.abilities -contains 'read') {
    $t = cu tree
    $t.tree.total
}
```

- `read` covers tree and screen capture and condition checks. `activate` covers foreground activation separately. Even a standard target may need `-Abilities read,activate` if the current foreground window has elevated or unknown privilege. `window` covers moves, resizing and closing. `input` covers keyboard, pointer and control actions. Default policy permits requests for `read` and `activate` only. To explicitly use an approved elevated route on a standard binding, add `-Elevated` to the operation.
- Permissions are checked per step. Preflight rejection, a simple delay and cached reads do not consume operations. Dispatched input with an unknown outcome can still count. Fresh trees consume quota. Emergency stop retains grants by default, with time still passing.
- `cu notifications` lists elevated activity notices. `-Notification off`, `first`, `grant` or `always` requests no notices, the first use, first use per grant or every operation. Optionally specify `-Session`. Minimum policy still applies.
- `cu withdraw -Id $r.requestId -Version $r.version` withdraws a pending request. `cu revoke -Id $r.requestId` revokes a grant. `cu release` ends your binding. `cu brokerStop` affects other sessions using the shared Broker. Check scope before shutting it down.

See [operations and when settings take effect](Operations.md).
