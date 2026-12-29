# Pages, search and task receipts

[Guides](../Index.md) · [简体中文](../Cn/Results.md)

Choose the ID that belongs to the data you need.

| ID | Source | How to read it |
| --- | --- | --- |
| `resultId` | Supported command with `-Paged` | `result` reads characters from a fixed response |
| `snapshot` / `snapshotId` | A `tree` capture | `snapshot`, `find` and `element` read [nodes and fields](Accessibility.md) |
| `taskId` | Input, capture or batch | `task` returns progress or the outcome. `history` returns recent step receipts |

## Read page two or a section of it

`-Full` expands the PowerShell display. `-Json` returns JSON. `-Paged` works with `windows`, `info`, `sessions`, `owner`, `status`, `doctor`, `config`, `gui`, `tasks`, `snapshot`, `find`, `diff` and `run` without captures.

```powershell
$first = cu windows -Paged
$first | Select-Object cached, resultId, page, totalPages, pageLength
if ($first.cached -and $first.totalPages -ge 2) {
    $page = cu result -Id $first.resultId -Page 2
    $part = cu result -Id $first.resultId -Page 2 -Offset 0 -Count 120
    $part.text
}
```

Pages start at 1 and offsets within a page start at 0. A page defaults to 4000 Unicode code points. `-Count` stops at the page boundary. Follow `nextOffset` within a page or `nextPage` to change pages. Page boundaries can split a JSON field. For a control query, text pages cover just the nodes returned by that query. Use the original query's `nextOffset` to fetch another group of nodes.

## Search a cached response

```powershell
if ($first.cached) {
    $hits = cu result -Id $first.resultId -Search 'editor'
    $hits.matches
    if ($null -ne $hits.nextSkip) {
        cu result -Id $first.resultId -Search 'editor' -Skip $hits.nextSkip
    }
}
```

Omit `-Page` for a search across page boundaries. Add `-Page 2 -Offset 0 -Count 120` to search only the first 120 characters of page two. Use `-Regex` and `-CaseSensitive` as needed. Each call returns up to 50 hits. `page` and `offset` locate the match start. `preview` contains up to 160 characters.

`cu results` lists the current identity and context's cached responses. `cu dropResult -Id $first.resultId` removes one and `cu clearResults` clears this scope. Defaults are 8 per scope, 64 MiB shared and 300 idle seconds. A response exceeding the cache budget returns `cached=false` with just the first page. Reading cached output never replays a command.

## Queue work and verify delivery

After [binding](Usage.md), add `-Queue` to `shot`, `tree`, `run` or a step mapped to a batch. Submission returns a job ID and deadline. After completion use `cu task -Id $job.taskId -Save` to [save images on the retrieving client](Input.md#run-a-batch).

```powershell
$job = cu shot -Queue -TtlSeconds 30
cu tasks
cu task -Id $job.taskId
cu history -Id $job.taskId
```

- `tasks` and `history` default to the current identity and context. `-Mine` covers your contexts, `-Session ID` selects an authorized session and `-All` requires runtime control. `cu task -Id $job.taskId` retrieves your own job and reports `queued` or `running` until ready. `-Cancel` requests cancellation. Already dispatched input can still take effect.
- Queue defaults are 128 jobs overall and 16 per session. `-TtlSeconds` defaults to 60, ranges from 1 to 3600 and starts at submission. Conditional waits also respect `-TimeoutMs`. Results normally last 300 seconds, subject to an 8 MiB shared budget and valid permission.
- `cu history` lists recent summaries. Add `-Id` for step details. `lastCompleted` starts at 0. `dispatch` is `notSent`, `sent` or `unknown`. `effect=unverified` means the actual outcome has yet to be verified.

Follow `next=wait` by checking the task again. For `verifyTarget` take a fresh screenshot or tree. For `inspectError` inspect the error. Input may have been delivered before a timeout, disconnect, attachment failure or file save error. Avoid automatic retries. Inside a PowerShell catch block check `$_.Exception.Data['detail']` and, on save errors, `$_.Exception.Data['completed']`.

### Missing screenshot context

`ScreenshotContextMissing` means the driver refused this step with `dispatch=notSent`. Earlier steps may have run. Check `$_.Exception.Data['detail'].steps[-1].screenshotReason` or the corresponding step in task history.

| screenshotReason | Meaning |
| --- | --- |
| `windowNeverRead` | The driver has not read the target window |
| `noScreenshot` | The window was read without a usable image, for example a tree-only read |
| `windowResized` | Window dimensions or display scale changed after capture |
| `captureFailed` | The image capture failed |
| `otherSession` | Another driver session holds the window image |
| `ambiguousWindow` | The target window is ambiguous |
| `unspecified` | The driver refused the action without a recognized reason |

Check the binding and the current window. If capture is allowed, run `cu shot` for that target in the same session and verify the coordinates. For `dispatch=unknown`, check the application state before deciding on any further input.
