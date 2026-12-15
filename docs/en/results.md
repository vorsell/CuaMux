# Result paging and search

[Home](../../README.md#english) · [中文](../cn/results.md)

[Choose an output mode](#choose-an-output-mode) · [Read page two](#read-page-two) · [Search cached text](#search-cached-text) · [Cache lifetime](#cache-lifetime)

## Choose an output mode

For a small text response to an AI assistant, use `-Paged`. For PowerShell filtering or the full structured record, choose `-Full` or `-Json`.

| Command | What you receive |
|---|---|
| `cu windows` | Compact display. Long output shows page one while retaining every pipeline record. Read `TcmPreview.ResultId` on the first record for a cached preview. |
| `cu windows -Full` | Original PowerShell records without the compact view. |
| `cu windows -Json` | Complete structured JSON. |
| `cu windows -Paged` | Only the first text page and its metadata. Even short results are cached. |
| `cu windows -Paged -Json` | JSON for the requested page and its metadata. |
| `cu run -File ./tests/read-only.json -Summary` | Execution counts for a bound window. |

Paging is available for windows, sessions, online history, status, `info`, `run` and selected other commands. Do not combine `-Paged` with `-Full`, `-Summary`, `-Shot`, `-Save` or `-Base64`. The text cache excludes image payloads. PowerShell hides Base64 in the default screenshot display but includes it in `cu shot -Json`. For `tree`, `find`, `element` and `diff`, follow the [tree continuation rules](accessibility.md#read-and-continue).

## Read page two

```powershell
Import-Module ./scripts/cu.psm1
$r = cu windows -Paged
$r
$id = $r.resultId
if ($r.totalPages -ge 2) {
    $second = cu result -Id $id -Page 2
    $second.text
    if ($second.pageLength -gt 100) {
        cu result -Id $id -Page 2 -Offset 100 -Count 500
    }
}
```

`cu windows` starts the Manager on demand. `cu result` reads cached text without listing windows again or replaying a workflow. A short window list may fit on one page.

- Pages start at 1. Offsets start at 0 within each page. TCM counts Unicode code points and fixes `pageChars` when it creates the result.
- At 4,000 characters per page, page two covers positions 4,001–8,000 in the original text. Offset 100 and count 500 on page two select positions 4,101–4,600. The response still reports page 2.
- `totalChars` and `totalPages` describe the entire result. `pageLength` describes the selected page. `count` is clipped at the page boundary. Continue with `nextOffset` on that page or `nextPage` on the next.
- Window lists cache compact rows. Other commands may return JSON lines. Pages can split a line, so an individual text slice may be invalid JSON.

## Search cached text

```powershell
cu result -Id $id -Search 'Notepad'
cu result -Id $id -Search 'Notepad|Calculator|计算器' -Regex
cu result -Id $id -Page 1 -Search 'Notepad' -CaseSensitive
$hits = cu result -Id $id -Search 'NORMAL'
if ($hits.nextSkip) {
    cu result -Id $id -Search 'NORMAL' -Skip $hits.nextSkip
}
```

Literal search ignores case by default. Omit `-Page` to search all text, including matches across page boundaries. With a page selected, add `-Offset` and `-Count` to restrict the search to a slice. Search ranges require an explicit page.

Each hit includes its starting `page`, page-relative `offset`, full `length` and a preview of up to 160 characters. Responses contain up to 50 hits subject to the character budget. Repeat the same query with `-Skip` set to `nextSkip` to continue. JavaScript regex patterns default to 512 UTF-16 code units and a 500 ms worker timeout.

## Cache lifetime

The commands below list cached results, remove one and clear everything for this owner and context. Deletion is permanent.

```powershell
cu result
cu result -Drop $id
cu result -Clear
```

Override the [defaults](../../config/default.json) in `config/user.local.json` as needed.

```json
{
  "results": {
    "pageChars": 4000,
    "maxResults": 8,
    "cacheSeconds": 300,
    "cacheMiB": 64
  }
}
```

Each owner and context pair holds up to eight entries. A shared estimated budget of 64 MiB applies across tasks. Eviction favors the least recently used results. A single oversized result returns a preview and `cached: false` without a reusable ID. Text results are separate from tree snapshots. Use the original owner and context. No bound window is required to read them.

Entries expire after 300 idle seconds by default. Manager exit discards them all. Without active sessions, an on-demand Manager may exit after only 60 idle seconds. For a longer review, use `cu start` beforehand and `cu stop` when idle afterward. For `RESULT_NOT_FOUND` check identity, service instance and eviction. Use `cu history -Full` to inspect offline logs without starting the service.
