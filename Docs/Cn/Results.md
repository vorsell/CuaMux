# 分页、搜索与任务回执

[使用指南](../Index.md) · [English](../En/Results.md)

先确定要读的是哪一种结果。三种编号不可互换。

| 编号 | 产生方式 | 后续读取 |
| --- | --- | --- |
| `resultId` | 支持分页的命令加 `-Paged` | `result` 按字符读同一份返回文本 |
| `snapshot` / `snapshotId` | `tree` 采集 | `snapshot`、`find`、`element` 按[控件和字段](Accessibility.md)读 |
| `taskId` | 输入、采集或批次 | `task` 查进度及结果，`history` 查最近的步骤回执 |

## 查看第二页或其中一段

`-Full` 展开本次 PowerShell 显示，`-Json` 输出 JSON。`-Paged` 可用于 `windows`、`info`、`sessions`、`owner`、`status`、`doctor`、`config`、`gui`、`tasks`、`snapshot`、`find`、`diff` 和不带截图的 `run`。

```powershell
$first = cu windows -Paged
$first | Select-Object cached, resultId, page, totalPages, pageLength
if ($first.cached -and $first.totalPages -ge 2) {
    $page = cu result -Id $first.resultId -Page 2
    $part = cu result -Id $first.resultId -Page 2 -Offset 0 -Count 120
    $part.text
}
```

页码从 1 开始，页内偏移从 0 开始，按 Unicode 码点计数。默认每页 4000 个字符。`-Count` 最多读到该页末尾。用 `nextOffset` 在本页续读，用 `nextPage` 换页。分页可能拆开 JSON 字段。对控件查询，文本分页只覆盖本次查询返回的节点，节点还有下一批时仍要使用原查询的 `nextOffset`。

## 搜索缓存

```powershell
if ($first.cached) {
    $hits = cu result -Id $first.resultId -Search 'editor'
    $hits.matches
    if ($null -ne $hits.nextSkip) {
        cu result -Id $first.resultId -Search 'editor' -Skip $hits.nextSkip
    }
}
```

省略 `-Page` 时跨页查找。指定 `-Page 2 -Offset 0 -Count 120` 时只查第二页前 120 个字符。支持 `-Regex` 和 `-CaseSensitive`。每轮最多 50 条，`page` 和 `offset` 指向匹配起点，`preview` 最长 160 个字符。

`cu results` 列出当前身份和 Context 的缓存。`cu dropResult -Id $first.resultId` 删除一份，`cu clearResults` 删除该范围内的全部。默认每个范围最多 8 份，全局共享 64 MiB，闲置 300 秒过期。超过单份可用预算时 `cached=false`，只有首屏，无法续读。读取缓存不会重新执行原命令。

## 排队与核验

[绑定窗口](Usage.md)后，可将 `shot`、`tree`、`run` 或映射为批次的动作加 `-Queue`。提交时不保存，成功排队只返回任务编号和期限。完成后可用 `cu task -Id $job.taskId -Save` 在取回端[保存图像](Input.md#一个批次)。

```powershell
$job = cu shot -Queue -TtlSeconds 30
cu tasks
cu task -Id $job.taskId
cu history -Id $job.taskId
```

- `tasks`、`history` 默认查询当前身份和 Context。`-Mine` 查自己的多个 Context，`-Session ID` 查指定会话，`-All` 需要运行管理权。`cu task -Id $job.taskId` 取回自己的任务，执行前返回 `queued` 或 `running`。加 `-Cancel` 请求取消，不保证撤回已投递的输入。
- 默认总容量 128，每会话 16。`-TtlSeconds` 默认为 60，可指定 1 至 3600 秒，从提交开始计算。带条件等待的批次还受 `-TimeoutMs` 限制。任务结果默认保留 300 秒，受 8 MiB 共享预算和授权有效性限制。
- `cu history` 列出近期摘要。加 `-Id` 查步骤。`lastCompleted` 从 0 计，`dispatch` 可为 `notSent`、`sent` 或 `unknown`。`effect=unverified` 表示尚未验证实际效果。

当 `next=wait` 时继续查任务，`verifyTarget` 时用新截图或新控件树核验，`inspectError` 时查看错误。超时、连接中断、附图或保存失败时都可能已经发生输入。不要凭错误自动重试。PowerShell 异常可能附带 `$_.Exception.Data['detail']`，保存失败时还可查 `$_.Exception.Data['completed']`。

### 截图上下文缺失

`ScreenshotContextMissing` 表示 Driver 明确拒绝了该步，`dispatch=notSent`。前面的步骤可能已经发生。查看 `$_.Exception.Data['detail'].steps[-1].screenshotReason` 或任务历史中的对应步骤。

| screenshotReason | 含义 |
| --- | --- |
| `windowNeverRead` | Driver 尚未读取该窗口 |
| `noScreenshot` | 读取过窗口但没有可用图像，例如只读了控件树 |
| `windowResized` | 之前采图后窗口尺寸或显示缩放变了 |
| `captureFailed` | 采图失败 |
| `otherSession` | 另一 Driver 会话持有窗口图像 |
| `ambiguousWindow` | 无法唯一确定对应窗口 |
| `unspecified` | 已明确拒绝，细分原因未知 |

检查绑定和窗口现状。允许采图时，在当前会话对目标执行 `cu shot` 并重新核对坐标。若 `dispatch=unknown`，应先验证应用状态，避免重复操作。
