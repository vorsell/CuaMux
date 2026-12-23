# 权限、审批与管理员操作

[使用指南](../Index.md) · [English](../En/Permissions.md)

从普通权限 PowerShell 启动。后台一直以普通权限运行。`cu start -Elevated` 只是预启动管理员代理（Broker），可能触发 Windows UAC，由本人处理。代理在线时，每个目标仍需有效授权。

## 设置与权限组

在「设置 → 权限组」维护两张表，首列固定为名称。

- **授权方案**的每行是一套方案，每列是一个可复用的权限组。
- **权限组**的每行是一个组。操作单独列出，设置按六类分别显示读取、应用和保存。点分类表头或在单元格按 Ctrl+Enter 可展开到具体设置。重启项不提供应用，标注「仅用户修改」的项只能分配读取权。

单击或按空格修改勾选。部分归属直接显示分数，例如 `7/16` 表示该列的 16 项权限中有 7 项属于本行。点分数可补齐当前列，点勾可清除。搜索只筛选列，隐藏的权限保持原样。每项权限最多归一个组，移出后禁用。双击首列或按 F2 改名。保存前核对影响，缩权立即生效，给已有对话增加权限要在预览中逐个选中。分组单独保存到 `Config/PermissionGroups.local.json`。

在左侧「权限」选择对话，按方案或自选权限组授权。后台把选择展开成单项记录，执行时直接检查对应权限、范围和期限。保留的组沿用原有授权，取消勾选会撤销该组。若预览后授权已过期或发生冲突，请重新预览。

“首次自动分配”可沿用管理设置、停用，或选择自定义组合。全局自动分配开关及审批、急停和恢复的限制仍然生效。升级后通过“批量归组”检查待分配的权限，选用推荐组、自选权限组或明确禁用。未处理的权限保持不可用。只有保存后才写回权限组文件。

读取、应用和保存按设置分别授予。授权读取目录或库路径时，`cu settings read` 会返回完整配置值。以下示例仅在获授权时可用。修改后请重新读取版本。`CONFIG_CHANGED` 表示需要核对最新设置再决定是否重试。

```powershell
$settings = cu settings read -Setting desktop.cacheMiB
cu settings apply -Version $settings.version -Changes @{ 'desktop.cacheMiB' = 48 }
```

`apply` 只改本次运行，`save` 只改用户文件。`cu assist settings -Setting desktop.cacheMiB` 需要面板辅助权，可定位对应项。`cu assist apply` 和 `cu assist save` 还要有字段权限。辅助权不包含代审、自我授权、直接绑定或点击可信面板。

## 普通动作审批

设置 → 审批 → 编辑审批规则。优先匹配单项，再匹配分类，最后用 `requests.operation`。单项覆盖保存在 `operationRules`，键名见表格。默认 `direct` 时，`close` 仍走 `twoStep`，除非另设窗口类或关闭操作规则。批次采用其中最严格的要求。`stopNow` 未指定时沿用 `stop`。紧急停止直接处理。

遇到 `APPROVAL_REQUIRED` 时查看 PowerShell 异常的 `$_.Exception.Data['detail']`，按 `next` 执行。若为 `askUserThenConfirm`，取得本次具体授权后用 `cu confirm -Id $id` 确认，随后在原命令加 `-Approval $id` 重发。示例见[关窗请求](../../Protocol/Examples/ClientApprovedClose.json)。`reviewer` 等受委派对话审核，`dialog` 等用户审核，`deny` 拒绝。调用方、目标、动作或参数变化需要新申请。审批不能代替管理员执行授权。

## 三类权限

| 需要做什么 | 获取方式与范围 |
| --- | --- |
| 管理后台或会话 | 默认首次有效启动者获得运行管理权。`cu status` 看 `access`。`cu relinquish` 交回管理权。策略允许时可 `cu takeover` 尝试接管，持有人未到可接管条件时返回 `CONTROL_BUSY` |
| 只管理会话 | `cu request -Kind management` 申请读取与会话管理，可用 `-Session` 限定。默认二阶段确认，获批后不含运行管理权 |
| 代审其他调用方 | `cu request -Kind reviewer` 可限定会话，仅由用户在面板授予。审批者不能审核自己的申请 |
| 在目标上执行管理员操作 | `cu request -Kind elevation` 绑定调用方、Context、会话、窗口、能力、时长和次数。管理权和审批权都不能替代执行授权 |

## 申请一次只读访问

先用 `cu windows` 核对标题、PID 和权限，把所选窗口 ID 存入 `$windowId`。在空闲 Context 中执行。`-Elevated` 在这里建立待授权绑定。下例申请读取，未申请输入。

```powershell
$w = cu waitWindow -WindowId $windowId -TimeoutMs 5000
$s = cu acquire -WindowId $w.id -Elevated -ProbeMode off
$r = cu request -Kind elevation -Abilities read -DurationSeconds 300 -MaxOperations 10
$r | Select-Object requestId, version, target, abilities, state, next, remainingSeconds
cu requests
```

待审批期限默认 120 秒。执行授权的默认值为只读、300 秒、最多 10 次。省略参数时后台会填入这些额度。TCM 0.4 省略时间和次数时没有额外的单次授权上限，迁移时应重新核对。实际以响应为准，审批可以缩小范围。

## 根据返回的 next 处理

| `next` | 下一步 |
| --- | --- |
| `openPanel` | 默认人工审核。即使 `cu start -Gui off` 启动，也能用 `cu gui requests -Id $r.requestId` 打开指定待审项，由用户批准或拒绝 |
| `askUserThenConfirm` | 先明确目标、动作、时长与次数。例如“申请在 5 分钟内读取这个管理员 VS Code 测试窗口的控件，最多 10 次。是否允许？”得到同意后仅由原调用方执行 `cu confirm -Id $r.requestId -Version $r.version`。该步骤只记录调用方确认 |
| `waitForReview` | 等委派审批者处理。有审批权的另一方用 `cu requests -Wait` 等待可审申请，核对后执行 `cu review -Id $item.requestId -Version $item.version`，拒绝加 `-Deny`。审批者不可用或等待超时会转人工 |
| `waitForActivation` | 仍在启动或验证。等待并用 `cu requests` 复查，避免重复申请 |
| `execute` | 核对实际授权范围、目标和剩余额度，再执行。拒绝、撤回、过期或授权失效时停止 |

若配置为 `direct`，本次后台还没有成功启动过真实代理时，首次仍需二阶段确认。代理已成功启动后，后续申请可由策略直接批准。每次都按实际返回的 `next` 处理。人工审批提醒默认以 10 秒为间隔合并，面板已聚焦时默认不提示。通知与 UAC 分开。

## 核验授权和收尾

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

- `read` 可读取树、截图和观察条件。`activate` 单独控制前台激活。普通目标遇到管理员或权限未知的前台窗口，也可能需要申请 `-Abilities read,activate`。`window` 用于移动、缩放、关闭等，`input` 用于键鼠和控件操作。默认策略只允许申请 `read` 与 `activate`。普通绑定如需显式选用已获批的管理员执行端，给对应动作加 `-Elevated`。
- 批次逐步复核。预检失败、单纯延时和读缓存不扣次数，已投递且结果未知的操作仍可能计次。重采控件树会消耗额度。急停默认保留授权，期限照常经过。
- `cu notifications` 查看管理员操作提示。`-Notification off`、`first`、`grant`、`always` 分别选择关闭、首次、每次授权首次使用、每次操作。可附 `-Session`，受最低通知策略约束。
- `cu withdraw -Id $r.requestId -Version $r.version` 撤回待审申请。`cu revoke -Id $r.requestId` 撤销授权。`cu release` 结束自己的绑定。`cu brokerStop` 会关闭共享代理，影响其他会话，需先核对范围。

详见[运行管理与配置生效时间](Operations.md)。
