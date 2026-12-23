# 读取、查找与操作控件

[使用指南](../Index.md) · [English](../En/Accessibility.md)

AXTree 是应用通过辅助功能接口暴露的控件树。它可能只包含窗口框架，也可能包含按钮、文本框和列表。先[绑定窗口](Usage.md)，然后根据任务选择读取方式。

| 要做的事 | 命令 | 是否重新访问窗口 |
| --- | --- | --- |
| 查探测状态 | `cu info` 的 `accessibility` | 可能刷新窗口信息，不重新读树 |
| 主动重探 | `cu probe` | 是，会影响同窗旧控件引用 |
| 采集并保留一份树 | `cu tree` | 是，返回 `snapshot` 和首批 `tree.nodes` |
| 浏览、查找、看详情、对比 | `snapshot`、`find`、`element`、`diff` | 只读缓存 |

普通绑定默认 `-ProbeMode async`，通常先等最多 200 毫秒，`pending` 表示还在进行。`sync` 在预算内等待，`off` 关闭自动探测。探测结果可按窗口复用。`limited` 表示可读内容有限，`available` 也不能保证每个控件可操作。

## 固定一份快照

```powershell
$t = cu tree -Count 30
$t.tree | Select-Object total, complete, actionable, nextOffset
$buttons = cu find -Snapshot $t.snapshot -Role button -Count 10
$buttons.nodes | Select-Object id, role, name, automationId, actions
```

`total` 是本次采集到的节点总数，`matches` 是满足条件的总数。`nodes` 仅含本页。默认返回 80 项，普通页最多 150 项，受输出大小限制可能更少。`complete` 表示上游采集完整性，翻到最后一页也不会补齐未采到的内容。

- 用 `cu snapshot -Id $t.snapshot -Offset $t.tree.nextOffset -Count 30` 继续读。仅当 `nextOffset` 有值时继续。筛选结果要对同一份快照重用相同筛选条件和对应的 `nextOffset`。
- `cu snapshot -Id $t.snapshot -Node $parent -Depth 0 -MaxChildren 20` 读取直接子节点。`-MaxChildren` 限制本页每个父节点下的数量。`find -Node` 搜索包含指定节点自身的子树。
- `cu snapshots` 列出缓存，`cu dropSnapshot -Id $old` 删除指定快照，`cu clearSnapshots` 清历史。删除当前快照须显式加 `-IncludeCurrent`。默认每个绑定最多 5 份，所有绑定共用 64 MiB，优先淘汰最久未使用的历史。默认 300 秒未用的历史会过期。当前快照受保护，但操作资格仍可能失效。

## 找到唯一控件再操作

把 `Preview` 改为目标实际名称。下例只读详情。

```powershell
$hit = cu find -Snapshot $t.snapshot -Role button -ExactName 'Preview' -States enabled -Interactive $true
if ($hit.matches -eq 1) {
    $id = $hit.nodes[0].id
    cu element -Snapshot $t.snapshot -Element $id
}
```

- 精确条件可组合 `-Role`、`-ExactName`、`-ExactValue`、`-AutomationId`、`-Interactive $true`、`-Actions set_value,text`、`-States enabled,focused`。指定多项动作或状态时要求全部满足。`-Name` 是调用方显示名。
- `cu find -Search 'save'` 默认在当前快照的名称和值中查找。`cu find -Field actions -Search '^tog' -Regex` 按每项动作匹配 .NET 正则。字段可选 `name`、`value`、`automationId`、`actions`，加 `-CaseSensitive` 区分大小写。
- `cu element -Snapshot $t.snapshot -Element $id -Field name -Offset 0 -Count 256` 分段读取长名称，值用 `-Field value`。这里的偏移按 UTF-16 代码单元计算，和结果分页不同。按 `nextOffset` 继续，避免从表情字符中间截断。`truncated` 和 `upstreamTruncated` 分别表示本地或上游截断。受保护字段不会提供明文。
- `snapshot`、`find`、`element` 可加 `-Frame $pic.frame.id`，查看与该帧相交的 `screenshot` 矩形。截图和快照必须对应同一窗口几何信息。

核实唯一命中、目标含义和可操作状态后，才使用 `cu click -Snapshot $t.snapshot -Element $id`。可编辑控件可尝试 `cu setValue -Snapshot $t.snapshot -Element $id -Text 'sample'`。`setValue` 走后台，可附加 `-WaitForFocus`，不接受 `-Foreground`。`type`、`press` 也可指定这对引用。`automationId` 用于定位，不能代替 `-Element`。动作列表只是应用报告的能力。

## 核对变化

在两次采集之间做一次预期操作，或等待应用自行变化。

```powershell
$new = cu tree
$delta = cu diff -Against $t.snapshot -Snapshot $new.snapshot -Paths
$delta.counts
$delta.changes | Select-Object kind, candidate, matchedBy, geometryOnly, fields
```

`-Against` 是基准，`-Snapshot` 是后一次采集。`-Summary` 只取统计，`-Paths` 带路径。`changed` 的 `fields` 给出各属性的前后预览，`geometryOnly` 标记仅位置或大小发生变化。配对存在歧义，或采集不完整使增删无法确认时，CuaMux 返回 `ambiguous` 并用 `candidate` 标出可能的变化。

用 `cu diff -Against $old -Snapshot $new.snapshot -AgainstNode $oldRoot` 只比较旧子树。自动匹配新根不可靠时返回 `SUBTREE_UNRESOLVED`，可用 `-Node $newRoot` 明确指定新树的根。节点 ID 各自属于对应的快照。

同窗写入、重新采集或重探可能使旧节点只能查看。等待某个按钮出现时，在总超时内重复 `tree → find`，每次指定新快照。只重读缓存不会看到后续变化。核验失败时先[查回执](Results.md)，不要自动重发点击。
