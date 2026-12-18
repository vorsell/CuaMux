# 管理权与提权

[返回首页](../../README.md#中文) · [进阶使用](advanced.md) · [English](../en/permissions.md)

[指定窗口提权](#指定窗口提权) · [策略与运行条件](#策略与运行条件)

**管理权**用于查看跨会话信息和管理服务。**管理员执行授权**控制某个窗口会话能否调用高权限后台。两者分开申请。修改 `-Owner` 不会转移管理凭证。

| 任务 | 命令 |
|---|---|
| 查询持有者、是否属于自己、闲置和接管条件 | `cu control -Status` |
| 申请、续期或交回管理权 | `cu control -Acquire`、`cu control -Renew`、`cu control -Release` |
| 查看自己的申请或单条记录 | `cu request -List`、`cu request -Status -RequestId $id` |
| 取消申请 | `cu request -Cancel -RequestId $id` |
| 管理者查看全部申请、拒绝待处理项 | `cu request -List -All`、`cu request -Deny -RequestId $id` |
| 查看、撤销当前会话的授权 | `cu elevate -Status -Context editor`、`cu elevate -Release -Context editor` |
| 管理者撤销全部运行时授权、单独关闭管理员后台 | `cu elevate -Release -All`、`cu elevate -Shutdown` |

默认由首次使用 `start`、`windows` 或 `acquire` 启动 Manager 的调用方取得管理权。诊断启动不自动授权。`cu request -Type Control` 与 `cu control -Acquire` 共用申请流程。若返回 `pending` 且 `confirmation` 为 `twoStep`，核对范围后由原申请方执行 `cu request -Confirm -RequestId $id`。持有者忙碌或未到接管时间时返回 `CONTROL_BUSY`。闲置超时只开放接管资格，无人接管时原持有者继续有效。

## 指定窗口提权

先核对当前会话绑定的窗口。向使用者说明操作目标、时长和允许的动作，例如“当前 VS Code 以管理员身份运行。申请在 5 分钟内读取这个测试窗口的控件并切换搜索侧栏，最多 10 次操作。”以下示例假定已经用 `cu acquire -Context editor ...` 绑定专用窗口。

```powershell
$r = cu elevate -Context editor -Abilities read,input -DurationSeconds 300 -MaxOperations 10 -Reason 'Inspect the test sidebar'
$r
```

确认范围后，在同一调用方执行下一段。仅在返回 `pending` 时确认。`direct` 可直接返回 `active`。

```powershell
if ($r.state -eq 'pending' -and $r.confirmation -eq 'dialog') {
    cu gui -RequestId $r.requestId
    # 用户在界面确认后，再运行下面的查询。
    $r = cu request -Status -RequestId $r.requestId
} elseif ($r.state -eq 'pending') {
    $r = cu request -Confirm -RequestId $r.requestId -ErrorAction Stop
}
if ($r.state -eq 'active') {
    try {
        cu tree -Context editor -Refresh
        cu elevate -Status -Context editor
    } finally {
        cu elevate -Release -Context editor
    }
}
```

- `cu request -Type Elevation -Context editor` 等价于 `cu elevate -Context editor`。新会话可用 `cu acquire -Elevated -Pid $targetPid -Context editor`，申请结果在 `.elevation` 中。失败或取消时保留普通会话。结束后照常 `cu release -Context editor`。
- 默认只有 `read`。`input` 包含键鼠与控件操作。`window` 允许激活、最小化、最大化、还原、调整位置和尺寸及请求关闭，仍须满足原命令的前台和确认条件。管理员通道禁止 `launch`、脚本执行和任意 RPC。授予输入权限前请考虑目标应用能执行的操作。
- 切换时复核原生窗口身份，无法唯一匹配就拒绝。切换后重新获取截图和控件引用。撤权清理对应快照和分页结果。批次先核对额度，实际提交的逻辑步骤计次，内部复核、缓存读取、跳过的步骤不计次。结果未知的输入仍计次，先查实际效果。
- `cu start -Elevated` 用于 Manager 离线时启动专用单后台，仅启动者能使用。已有普通实例返回 `NORMAL_INSTANCE_RUNNING`，此时可选择单会话提权。单后台或整个 Manager 已由管理员终端启动时，降权须释放会话、退出后在普通终端重启。
- TypeScript 通过 `client.control()`、`client.authorization("confirm", { requestId })`、`session.elevate({ abilities: ["read"] })` 和 `session.releaseElevation()` 访问同一套接口。凭证保存在客户端实例中。

## 策略与运行条件

只在可信的本地项目中使用提权。首次调用需 Windows x64 上的 .NET Framework 4.x C# 编译器。TCM 校验启动器和停止监听器的源码与指定 TC 二进制，按需编译临时启动器。启动器通过 Windows UAC 提权并核对进程和本地监听端口。`cu status` 的 `elevation` 显示管理员后台，双后台时 `backend` 显示普通 TC。普通 Manager 即使能通过高权限 TC 操作目标，直接查询目标令牌仍可能返回 `unknown`。[停止快捷键](operations.md#管理员窗口与停止快捷键) 可复用已授权的宿主复核前台权限，结果只用于判断监听覆盖范围。

在 `config/user.local.json` 覆盖 [默认配置](../../config/default.json) 的同名字段，重启 Manager 生效。

- `management.enabled`、`autoAssign` 分别控制开放管理权和首次分发。`takeoverIdleSeconds` 默认 1800，0 禁止闲置接管。`lifetime` 可选 `manager`、`session`、`timed`。定时租约使用 `durationSeconds`，按 `renewal` 的 `manual`、`management` 或 `activity` 续期。失败和自动轮询不续期。
- `requests.timeoutSeconds` 默认 120。`auto` 在配置启用 GUI 时使用 `dialog`，其他情况使用 `twoStep`。`dialog` 只接受[面板审批](operations.md#界面)。面板离线时可用 `cu gui -RequestId $id` 打开。`direct` 仍受授权策略和系统 UAC 约束。二阶段只能约束流程，无法证明本人已同意。
- `elevation.enabled`、`allowAtStartup`、`allowAtRuntime` 分别控制总开关、启动时和运行时申请。`elevateOnStartup` 默认关闭，打开后显式 `cu start` 新建实例时申请。`port` 默认 0，自动选择本地端口。
- 管理员后台 `lifetime` 默认为 `timed`，空闲 300 秒或最长 1800 秒后停止。设为 `manager` 可保留至主动关闭或 Manager 退出。`reuse` 默认 `session`，也可选 `owner` 或 `manager`。复用后台仍需单独申请任务授权。配置范围不符时返回 `ELEVATION_SCOPE_BUSY`。
