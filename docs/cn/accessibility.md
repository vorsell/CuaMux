# 无障碍树与控件操作

[返回首页](../../README.md#中文) · [English](../en/accessibility.md)

[识别控件](#识别控件) · [能力探测](#能力探测) · [读取与续页](#读取与续页) · [正则与大小写](#正则与大小写) · [历史快照](#历史快照) · [增量对比](#增量对比) · [控件范围](#控件范围) · [控件操作](#控件操作)

## 识别控件

无障碍树（AXTree）记录应用提供的控件角色、名称、值、状态和层级。先用 `cu windows` 找到真实标题，替换下面的 `计算器`。例子只读，便于在其他语言环境中核对按钮和显示区名称。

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

本次测试中，中文科学计算器提供 59 个节点。数字键名称为 `一`、`二` 等，运算符为 `加`、`等于`。显示值在 `static_text` 的 `name` 中，例如 `显示为 46`。同一按钮执行运算后可能由“清除”变成“清除条目”。使用[首页示例](../../README.md#中文)前，按本机返回值调整标签。

后续片段各自演示一个功能。请先用 `$s = cu acquire -Title '计算器'` 绑定，结束时用 `cu release -Session $s.session`。示例中的数字 ID 仅用于说明。

## 能力探测

绑定窗口的 `cu acquire` 和 `cu target` 返回 `accessibility` 摘要。默认异步探测，最多等 200 ms 就返回。出现 `pending` 时可以照常截图，稍后在同一 Owner 和 Context 调用 `cu info` 查看结果。终端不会持续刷新，普通查询不会发起新的探测。

```powershell
$s = cu acquire -Title '计算器' -Context demo -ProbeMode async -ErrorAction Stop
try {
    $s.accessibility
    (cu info -Context demo -Diagnostic).accessibility
} finally {
    cu release -Context demo -Session $s.session | Out-Null
}
```

| 用法 | 行为 |
|---|---|
| `-ProbeMode async` | 默认模式。等候时间由 `probeWaitMs` 控制，设为 0 立即返回。后台预算 `asyncProbeTimeoutMs` 默认 8000 ms。 |
| `-ProbeMode sync` | 同步等候。普通预算 `probeTimeoutMs` 默认 1500 ms。如果本次是该 TC 实例的首次实际 GetTree，改用 `firstProbeTimeoutMs`，默认共 3000 ms。正式读取和异步探测也会消耗首次机会。 |
| `-ProbeMode off` 或 `-NoProbe` | 不发起新探测。仍可读已有摘要或进行中的状态，也可显式读取控件。 |
| `cu info -ForceProbe -ProbeTimeoutMs 5000` | 忽略缓存并同步复查。也可用于绑定。`-ForceProbe`、`-NoProbe`、`-ProbeMode` 三选一。 |

在 [本机配置](setup.md#本机配置) 的 `accessibility.probeMode` 设置默认模式。单次 `-ProbeTimeoutMs` 可覆盖探测预算（100–60000 ms），不改变异步返回时间。实际 RPC 受 `rpcSeconds` 限制。同步等待还受请求截止时间限制。窗口忙时跳过，后端不支持时不发请求。

按窗口 ID、代次和 PID 共享摘要，不跨窗口或共享节点、快照 ID。优先从有效快照提取摘要，复用同窗结果和正在进行的采集。正式读树等待同窗探测收尾，再采集自己的完整快照。后台任务不会持续占用窗口锁。释放、重新绑定后没有其他会话使用旧窗口时，丢弃未完成任务的迟到结果。

`source` 表示来源，可能为 `probe`、`snapshot`、`cache`、`shared`、`skipped` 或 `backend`。`elapsedMs` 是采集耗时，`waitedMs` 是这次查询等待的时间。`cu info -Diagnostic` 在有记录时还显示 `firstGetTree`、`timeoutMs`、`rpcMs`、`parseMs`。RPC 计时含 SDK 调用和响应解码，解析计时覆盖 TCM 的快照处理和树索引。审计中 `getTree` 事件不含控件内容。

`coverage` 只描述采集范围。仅标题栏及其后代为 `window`，存在正文为 `content`，发现可交互的内容节点为 `interactive`，空树为 `none`，证据不足为 `unknown`。标题栏中的自定义按钮仍可搜索和操作。结合 `titleBarNodes`、`contentNodes`、`interactiveContentNodes` 和 `sourceTruncated` 判断是否需要完整读取。仅标题栏返回 `limited`，不会限制后续操作。`available` 也不保证能读取浏览器正文。暂时结果如 `timeout`、`limited` 默认缓存 30 秒。

探测会结合窗口边界、控件属性和标题栏归属判断独立的系统按钮。轻量探测只看到标题栏时，仍可通过 `cu tree` 核对完整内容。

用 `cu windows -Privilege` 按需查看权限。`acquire`、`target`、`info` 同时返回 `privilege`，`-NoProbe` 也能取得。字段 `manager`、`executor`、`target` 分别表示 Manager、TC 执行进程和目标。`relation=lower` 表示 TC 完整性级别低于目标。若 Windows 拒绝查询，可能得到 `unknown` 和 `access_denied`。用 `cu info -Diagnostic` 查看可用的完整性数值、进程创建时间和失败环节。权限未知时不能据此判定目标为管理员。

**强制探测会撤销同窗控件的操作资格。** 查看 `invalidatedActionableSnapshots` 核对撤销数量，旧树仍可查看和对比。重新绑定 `target` 会清空本会话快照，`-NoProbe` 不改变这一行为。

## 读取与续页

```powershell
$t = cu tree -Refresh
$hit = cu find -Snapshot $t.snapshotId -Role button -Name '加' -Exact -Path
if ($hit.matches -eq 1) {
    $id = $hit.nodes[0].id
    cu element -Snapshot $t.snapshotId -Id $id -Path
    cu tree -Snapshot $t.snapshotId -Node $id -Depth 3
}
```

| 命令 | 作用 |
|---|---|
| `cu tree -Depth 5 -MaxNodes 150 -MaxChildren 50` | 限制相对深度、总节点数和每个父节点的直接子节点数。默认折叠无名称、无内容且只有一个子节点的普通容器。`-Raw` 取消折叠，仍受预算限制。 |
| `cu tree -Node 10 -Offset 50 -Count 50 -Snapshot $t.snapshotId` | 假设节点 10 有 100 个子节点，继续查看第 51 到 100 个。顶层续读省略 `-Node`。 |
| `cu find -Name '设置' -Value '开' -Exact -Node 10` | 在指定子树内组合筛选。名称和值默认忽略大小写做包含匹配，`-Exact` 改为全文匹配。省略 `-Node` 搜索已采集的整棵树，不受展示深度影响。 |
| `cu find -Interactive -Path -Offset 0 -Count 20` | 根据角色、状态和动作推测可交互控件，返回原始节点 ID 路径。下一页使用相同条件及 `nextOffset`。 |
| `cu element -Id 35 -Text -Field value -Offset 500 -Count 500` | 按 Unicode 码点分段读长文本。可选 `name`、`value`、`description`，省略字段时优先取值，其次名称和说明。 |

数字 ID 是示例。偏移从 0 开始。建议续读都指定原 `-Snapshot`。普通输出保留结构化属性，用 `-Json` 获取机器可读结果。返回的 `rawDepth` 为 TC 深度，`displayDepth` 为折叠后深度，`relativeDepth` 从当前子树根重新计算。

- `outputTruncated` 说明本次输出仍有未展示内容。`continuations` 提供父节点、偏移、剩余数量和原因（深度、子节点数、总数或字符预算）。长字段有 `nameLength` 等提示，可用 `element -Text` 取回。
- `sourceTruncated` 反映 TC 的采集限制。未收到明确标记时为 `null`，此时 `searchComplete` 为假。未采集的控件无法靠翻页找回，虚拟列表也可能只暴露已加载的部分。可调整采集配置并重新读取。
- 界面自行变化时用 `cu tree -Refresh` 或 `cu find -Refresh`。历史引用须显式指定快照 ID。控件文本可能包含个人数据，分享输出前请先检查。审计不记录节点、搜索表达式、正文或差异值。
- 在 `config/user.local.json` 的 `accessibility` 调整默认值，服务重新启动后生效。轻量探测默认深度 5、30 个节点。正式采集默认深度 20、2000 个节点（`fetchMaxDepth`、`fetchMaxNodes`）。单字段预览 200 个字符，单次紧凑 JSON 预算 12000 个字符。缓存与搜索设置见下文。

## 正则与大小写

```powershell
cu find -Regex -Name '^(加|等于)$' -Role button
cu find -Regex -Value '\d+%' -Count 10
cu find -Name 'README' -CaseSensitive -Exact
```

`-Regex` 使用 JavaScript 正则语法，传表达式本身，不加斜杠和标志。至少提供 `-Name` 或 `-Value`，同时提供时两者都要匹配。与 `-Exact` 互斥。默认忽略大小写，`-CaseSensitive` 也适用于普通包含和全文匹配。角色和状态保留原来的筛选规则。支持 `-Node`、`-Path`、`-Interactive`、`-Bounds` 和分页。匹配使用已采集并屏蔽密码值的完整字段，不受展示预览长度影响。

单个表达式默认最多 512 个 UTF-16 代码单元（`maxRegexLength`），语法错误报 `INVALID_REGEX`，超长报 `REGEX_TOO_LONG`。匹配在按需创建的工作线程内执行，单次默认 500 ms（`regexTimeoutMs`）。超时返回 `REGEX_TIMEOUT` 并终止线程，下次按需重建。普通查找不启动线程。

## 历史快照

下例先删除较新的树，再检索旧树。最后的 `-Clear` 会丢弃整个会话的树，请按需执行。

```powershell
$a = cu tree -Refresh
$b = cu tree -Refresh
cu snapshot
cu snapshot -Drop $b.snapshotId
cu find -Snapshot $a.snapshotId -Name '加'
cu snapshot -Clear
```

- `cu snapshot` 只列本会话的元数据和内存用量。列表按最近访问时间排列，`current` 标记最新采集，`actionable` 标记能否用于控件输入。查看列表不续期快照。`-Drop` 删除指定项，`-Clear` 清空本会话。删除当前项后不提升历史项，普通树查询会重新采集。
- 每会话默认 5 份（`maxSnapshots`），其中当前 1 份受容量保护，历史最多 4 份。新增时先按本会话、再按全局淘汰最久未访问的历史项。读取、搜索和对比会更新最近访问时间，不改变采集顺序。比较期间保护基准。容量不足时允许替换本会话未被占用的当前项，仍放不下会返回 `SNAPSHOT_CACHE_FULL`。单份默认 4 MiB（`snapshotMiB`），全局默认 64 MiB（`cacheMiB`），均按缓存估算，与进程总内存有区别。
- 所有快照默认闲置 300 秒（`cacheSeconds`）过期，包括当前项。心跳不续期快照。重新绑定、释放、租约过期、确认目标失效或服务退出会清理相关快照。自动能力探测不占槽位。快照只在内存中保存。
- `snapshotId` 是 TCM 签发的会话内引用，须完整传递。丢弃、过期、跨会话、重启后使用旧 ID 都会返回 `STALE_SNAPSHOT`，不会自动切到另一份树。控件 ID 仅在所属快照中有效。历史快照不能用于输入。

## 增量对比

```powershell
$base = cu tree -Refresh
# 等界面发生变化后，采集一次新树并返回第一页
$d = cu diff -From $base.snapshotId -Count 20 -Path
$d
if ($null -ne $d.PSObject.Properties['nextOffset']) {
    cu diff -From $d.fromSnapshotId -Snapshot $d.snapshotId -Path -Offset $d.nextOffset -Count 20
}
cu diff -From $d.fromSnapshotId -Snapshot $d.snapshotId -Summary
```

- `cu diff` 将当前快照作为基准，重新调用一次 GetTree。没有当前项时返回 `DIFF_BASELINE_MISSING`。`-From` 可指定任意仍在本会话缓存中的基准。每次新采集都可能撤销旧控件的操作资格。
- 同时指定 `-From` 和 `-Snapshot` 时只使用这两份缓存。续读必须传同一对 ID，保留原 `-Node`、`-Bounds` 和 `-Path` 条件。`-Node` 取基准树内的节点 ID。`-Summary` 只返回统计和覆盖情况。`-Bounds` 添加屏幕坐标对比，默认忽略位置变化。
- `added`、`removed`、`changed`、`ambiguous` 分别表示新增、移除、变化和待确认记录。按名称、角色、父级、相邻节点和位置推断身份。无法确认时标为 `ambiguous`，重复控件可能产生多条待确认记录。字段比较包含名称、内容、描述、角色、状态、动作和可确认的父级变化。不要根据推断的对应关系自动点击。
- `beforeSourceTruncated` 和 `afterSourceTruncated` 分别说明两次采集的覆盖情况。若判断增删所需的一侧被截断或覆盖未知，`reason=coverage` 和 `candidate` 提示可能的增删。`comparisonComplete` 仅在两侧均明确完整且无待确认记录时为真。`outputTruncated` 表示显示预算或字段截断，只有返回 `nextOffset` 时才有下一页。

## 控件范围

`cu tree` 和 `cu find` 默认省略坐标。加 `-Bounds` 返回屏幕坐标，指定 `-Space` 也会自动显示范围。`cu element` 默认就有屏幕范围。读取当前窗口的同一份树时可以切换坐标空间。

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

结果中的 `space` 标明坐标空间。`bounds` 包含左上角 `x`、`y` 和 `width`、`height`。无有效范围时为 `null`。

| 空间 | 坐标依据 |
|---|---|
| `screen` | TC 提供的全局逻辑坐标。位于主屏左侧或上方时可为负数。 |
| `window` | 减去采集时 TC 窗口边界的左上角。原点与窗口输入坐标一致，包含边框偏移。 |
| `screenshot` | 当前会话最近一张有效截图的像素坐标。必须传 `-Frame`，返回结果含 `frameId`。先与截图裁剪区域求交，再按实际图像尺寸缩放并向外取整。完全落在截图外时返回 `null`。 |

控件范围计入输出预算，开启后每页可能显示更少节点。范围只反映采集时的布局，不能保证控件可见或可点击。采集期间窗口移动可能返回 `WINDOW_CHANGED`。缓存的窗口位置、尺寸或显示器与当前不符时返回 `STALE_SNAPSHOT`，请刷新树。截图被替换、过期或几何变化时需重新截图。界面内容自行变化时应重新采集两者。

## 控件操作

以下示例会点击一次数字键并回读。每次实际投递后，下一次操作应重新定位。

```powershell
$hit = cu find -Refresh -Role button -Name '一' -Exact
if ($hit.matches -eq 1) {
    cu click -Snapshot $hit.snapshotId -Id $hit.nodes[0].id
    cu find -Refresh -Role static_text -Name '显示为'
}
```

- `cu set` 请求替换整个值，传入 `-Value ''` 表示请求清空。能否写入取决于控件。不要把敏感值直接写入脚本或终端历史。
- `cu click x y` 仍按坐标操作。控件点击要求 `-Snapshot` 和 `-Id` 成对提供，不接受坐标、鼠标按钮、重复次数或修饰键。两种控件操作都默认后台投递。显式 `-Foreground` 须已聚焦。
- 同一窗口一旦重新采集，包括其他会话读取新树或手动探测，旧树仍可用于查看，但不能再投递。发出输入或窗口操作前会撤销同窗快照的操作资格。旧数据保留供显式读取和对比，普通树查询会重新采集。出现 `STALE_SNAPSHOT` 时，用 `cu find -Refresh` 重新定位并确认控件。
- `verified: false` 表示只收到投递报告。可用新的 `cu find`、`cu tree` 或截图检查结果。失败或超时先核对实际状态，TCM 不重试控件动作，也不会回退到鼠标点击或键盘输入。
- Workflow 使用 `action: "click"` 或 `action: "set"`，传入当前会话的 `snapshotId`、`id`，改值时另传 `value`。不要将动态 ID 写死在复用流程中。连续操作需要重新定位，建议使用脚本。

滚动到指定控件的 `scroll-into-view` 目前会返回 `UNSUPPORTED`。如需按坐标操作，请参阅[截图与坐标](usage.md#截图与坐标)。
