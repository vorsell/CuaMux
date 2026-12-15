# 结果分页与搜索

[返回首页](../../README.md#中文) · [English](../en/results.md)

[选择输出](#选择输出) · [读取第二页](#读取第二页) · [搜索缓存](#搜索缓存) · [缓存生命周期](#缓存生命周期)

## 选择输出

想让 AI 只收到一小段文字，优先用 `-Paged`。如果接下来要用 PowerShell 过滤窗口对象或读取完整结构，选择 `-Full` 或 `-Json`。

| 命令 | 终端与脚本收到什么 |
|---|---|
| `cu windows` | 精简显示。超长时预览第一页，管道仍有全部记录。可通过第一条记录的 `TcmPreview.ResultId` 取得超长结果 ID。 |
| `cu windows -Full` | 原始 PowerShell 记录，绕过精简显示。 |
| `cu windows -Json` | 完整结构化 JSON。 |
| `cu windows -Paged` | 只返回文本第一页和定位信息。短结果也缓存。 |
| `cu windows -Paged -Json` | 将这一页及元数据序列化为 JSON。 |
| `cu run -File ./tests/read-only.json -Summary` | 只看执行统计，需绑定窗口。 |

适用于窗口、会话、在线历史、状态、`info`、`run` 等支持分页的命令。`-Paged` 与 `-Full`、`-Summary`、`-Shot`、`-Save`、`-Base64` 互斥。图片数据不进入文本缓存。截图默认显示隐藏 Base64，`cu shot -Json` 仍会输出它。`tree`、`find`、`element` 和 `diff` 各有[专用续读规则](accessibility.md#读取与续页)。

## 读取第二页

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

`cu windows` 会按需启动服务。`cu result` 只读缓存，不重新枚举窗口，也不会重放 Workflow。窗口较少时可能只有一页。

- 页码从 1 开始，页内偏移从 0 开始。按 Unicode 码点计数。`pageChars` 在生成结果时固定。
- 每页 4000 个字符时，第二页对应全文第 4001～8000 个字符。页内偏移 100、读取 500 个字符，对应第 4101～4600 个字符。返回的 `page` 仍是 2。
- `totalChars` 和 `totalPages` 描述全文，`pageLength` 描述当前页。`count` 为实际返回长度，超出页尾时截到页尾。用 `nextOffset` 继续本页，用 `nextPage` 换页。
- 窗口列表缓存的是显示行。其他结果可能是多行 JSON 文本。分页可能截在一行中间，不能假定每片都是完整 JSON。

## 搜索缓存

```powershell
cu result -Id $id -Search 'Notepad'
cu result -Id $id -Search 'Notepad|Calculator|计算器' -Regex
cu result -Id $id -Page 1 -Search 'Notepad' -CaseSensitive
$hits = cu result -Id $id -Search 'NORMAL'
if ($hits.nextSkip) {
    cu result -Id $id -Search 'NORMAL' -Skip $hits.nextSkip
}
```

默认忽略大小写，按字面查找。省略 `-Page` 搜索全文，可以跨页命中。指定页码时只查该页，加入 `-Offset` 和 `-Count` 可以缩小范围。搜索时使用这两个参数必须同时指定页码。

每条命中给出起始页 `page`、页内 `offset`、完整命中长度 `length` 及最多 160 个字符的预览。每次至多 50 项，仍受输出预算限制。收到 `nextSkip` 时保留原搜索条件，用 `-Skip` 跳过已返回的命中项。正则使用 JavaScript 语法，默认最多 512 个 UTF-16 代码单元，工作线程默认超时 500 ms。

## 缓存生命周期

以下三条分别列出结果、删除一条、清空当前 Owner 和 Context 的全部结果。删除后无法恢复。

```powershell
cu result
cu result -Drop $id
cu result -Clear
```

在 `config/user.local.json` 中按需覆盖[默认设置](../../config/default.json)。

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

每个 Owner 与 Context 组合最多保留 8 条，所有任务共享 64 MiB 估算预算，按最近最少使用顺序淘汰。单条超预算时只返回预览和 `cached: false`，没有可续读的 ID。缓存与 AXTree 快照分开，读取时复用原 Owner 和 Context，无需绑定窗口。

结果默认闲置 300 秒后过期，Manager 退出时全部消失。没有活跃会话时，按需启动的服务可能在空闲 60 秒后先退出。需要长时间查看时可提前 `cu start`，结束后在服务空闲时 `cu stop`。`RESULT_NOT_FOUND` 时核对身份、服务实例和是否已淘汰。离线历史可用 `cu history -Full`，无需启动服务。
