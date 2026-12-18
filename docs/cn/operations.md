# 托盘、暂停与排队

[首页](../../README.md#中文) · [管理权与提权](permissions.md) · [English](../en/operations.md)

[界面](#界面) · [暂停与停止](#暂停与停止) · [排队](#排队) · [定时关闭](#定时关闭)

## 界面

运行 `cu gui` 即可打开面板。重复调用会复用现有窗口。只打开管理界面不会启动 TC，也不会触发 UAC。面板和快捷键各自按需使用 Windows x64 的 .NET Framework 4.x 编译器，默认关闭。

| 目的 | 命令 |
| --- | --- |
| 只影响本次新启动，可选 `off`、`tray`、`window` | `cu start -Gui tray` 或 `cu restart -Gui window` |
| 打开某页或定位申请 | `cu gui -Page Sessions`、`cu gui -Page Permissions`、`cu gui -Page Settings`、`cu gui -RequestId $id` |
| 显示、收回托盘、重启或退出界面 | `cu gui -Show`、`cu gui -Hide`、`cu gui -Restart`、`cu gui -Exit` |
| 分别查看界面、普通后台和执行状态 | `$s = cu status -Full`，查看 `$s.gui`、`$s.backend`、`$s.execution` |

重复 `start -Gui` 只提示已有实例。普通调用方能唤回窗口，隐藏、重启和退出界面需要启动者或运行管理权。双击托盘也可打开。窗口已显示时，Windows 仍可能拒绝前台焦点，分别看 `visible` 和 `focused`。

在 `config/user.local.json` 中只合并需要的字段。以下示例启用托盘和中文界面，沿用系统主题。

```json
{
  "gui": { "enabled": true, "startupMode": "tray", "language": "zh", "theme": "system" }
}
```

- 窗口顶部的语言按钮即时切换中文和英文。当前 Manager 记住选择，单独重启面板仍有效。下次启动使用 `language` 的 `system`、`zh` 或 `en`。修改[界面文案](../../gui/strings.json)后执行 `cu gui -Restart`。主题可选 `system`、`light`、`dark`。
- `startWithManager`、`closeToTray`、`minimizeToTray`、`restartOnCrash` 默认开启。60 秒内最多自动重启 3 次，可调整 `restartWindowSeconds` 与 `restartLimit`。手动退出不触发重启。用户备注、权限、暂停和计划由当前 Manager 保存。
- 会话页显示已有探测摘要，不重新采集 AXTree 或续租。管理者可用 `cu manage pause -Session $id`，也支持 `resume`、`renew`、`release`。权限页可以委派只读、会话管理或运行管理，勾选限定范围时先在会话页选定目标。委派是单持有者，转交后旧凭证失效。
- `requests.confirmation=auto` 根据 **配置里的** `gui.enabled` 选择界面审批或二阶段确认。临时显示参数不改变策略。要求界面审批时，关闭面板不会开放命令行确认。用原调用方执行 `cu request -Status -RequestId $id` 领取批准后的管理凭证。
- `gui.selfPolicy` 默认 `deny`，可改为 `readOnly` 或 `allow`。确认窗口打开期间阻止自动输入投递，防止用 TCM 自批授权。界面保护限于 TCM 自身请求，无法隔离共享系统账号下的其他程序。

## 暂停与停止

运行管理者可执行 `cu pause`、`cu resume`、`cu emergency`。默认的 `afterStep` 完成当前步骤后停止，`cu pause -Policy finish` 允许当前命令或批次收尾，`cancelPending` 中止等待并取消后续步骤。`cu pause -Drain` 拒绝新业务请求，允许已接收的工作收尾。诊断与管理保持可用。

紧急停止会取消队列和剩余步骤，尝试释放按键与鼠标。已经交给 TC 的单次输入仍可能到达窗口，包括拖拽继续移动到终点。默认保持停止直至手动恢复。查看 `(cu status -Full).execution` 的 `completed`、`cancelled`、`unknown` 和 `releaseUnconfirmed`。出现结果未知或释放未确认时，先检查真实窗口和键鼠状态，避免重复操作。

可单独开启 `emergencyStop.enabled`。默认组合为 `Ctrl+Alt+F10`。`hotkey` 可单独设为 `F10` 等功能键（F1–F24，排除 F12），此时需松开所有修饰键才会触发。普通字母、数字仍须搭配修饰键。`consume=true` 拦截匹配的触发键，`false` 让前台应用继续收到按键。监听器只跟踪触发键与修饰键，忽略 Windows 标记为注入的按下、抬起和组合键，包括 TCM 合成输入。其他模拟输入也会被排除。没有注入标记的虚拟硬件无法据此区分。拦截模式在启动时检查冲突，不长期占用系统组合键注册。注册冲突或初始化失败见 `(cu status -Full).emergencyStop`。关闭 `requireManualResume` 会在清理完成且至少经过 1 秒后恢复接单，不重放任务。

查看 `(cu status -Full).emergencyStop` 时，`hookReady` 只表示监听器安装成功。`ready` 还要求监听器权限足以匹配当前前台窗口，不能保证下一次按键一定送达。切换窗口后重新查询。`listenerLevel` 和 `foregroundLevel` 是两端的实际权限级别。

| `coverage` | 含义 |
| --- | --- |
| `inactive` | 未启用、尚未就绪或启动失败 |
| `compatible` | 监听器与前台窗口同级或更高 |
| `insufficient` | 前台权限更高，可能收不到快捷键，也无法保证拦截 |
| `unknown` | 无法核实当前权限，不能据此判断目标已提权 |

当状态为 `insufficient` 或 `unknown` 时，请使用托盘或面板的紧急停止。运行管理者也可以用 `cu emergency`。

#### 管理员窗口与停止快捷键

监听默认关闭。需要在管理员窗口前台使用时，可在 `config/user.local.json` 里合并以下配置，重启 Manager 后生效。

```json
{
  "emergencyStop": {
    "enabled": true,
    "hotkey": "Ctrl+F10",
    "followElevation": true
  }
}
```

- `followElevation` 默认开启。监听先使用 Manager 的权限。通过 [运行时授权或启动提权](permissions.md) 启用管理员后台后，监听切换到该宿主的独立线程。它不会单独申请 UAC，也不会扩大任何会话的执行权限。设为 `false` 可固定使用本地监听。
- 撤销单个会话授权后，管理员后台可能仍然运行。监听随该后台保留，后台退出后恢复本地监听。切换时可能有短暂无监听的间隔，请松开组合键，等 `hookReady` 后重新按下。无法确认旧监听已退出时会等待，避免两个监听器同时拦截。
- `(cu status -Full).emergencyStop` 中的 `source` 表示当前或正在启动的监听来源，取值为 `local`、`elevated` 或 `inactive`。`switching` 表示正在切换或启动，`fallback` 给出异常回退原因，`error` 给出当前故障。
- 管理员监听就绪且普通 Manager 无法核实前台权限时，状态查询可请宿主只复核当时的前台进程，最多等待 100 毫秒。进程不符或无法确认时保留 `unknown`。快捷键不覆盖 Windows 安全桌面，包括在该桌面显示的 UAC 提示。

## 排队

默认同步执行。下例假设 `editor` 已绑定窗口，使用同一调用方和上下文查询任务。

```powershell
$t = cu info -Context editor -Queue -QueueTtlSeconds 30
cu task -Context editor -Id $t.taskId
cu task -Context editor -List
```

- `cu task -Context editor -Id $t.taskId -Cancel` 可取消任务。只支持已绑定的桌面动作。排队不支持 `-Save` 和 `-Paged`。任务 ID 只表示已接收，查询 `state`、`dispatched` 和 `result` 判断结果。
- `queue.ttlSeconds` 默认 60 秒，上限 3600 秒，限制排队时长。默认全局 128 条，每会话 16 条。结束后的结果最多保留 300 秒，总预算 8 MiB。超大结果可能省略，过期、释放会话、撤权和缓存淘汰都可能使结果不可用。
- `pause.whilePaused` 默认 `queue`，需要显式 `-Queue`，可改为 `reject`。普通恢复不会执行积压输入。确认目标与动作后，用 `cu resume -IncludeInput` 放行仍然有效的输入。已暂停的会话需先单独恢复。恢复时复核权限、目标、几何信息和引用。排队的点击保留同窗操作链归属，不持执行锁。

## 定时关闭

| 触发条件 | 命令 |
| --- | --- |
| 一小时后 | `cu stop -AfterSeconds 3600` |
| 连续一小时无业务操作 | `cu stop -IdleSeconds 3600` |
| 连续一小时无会话 | `cu stop -IdleSeconds 3600 -WhenNoSessions` |
| 下一个本地时间 23:30 | `cu stop -At '23:30'` |
| 查询、取消 | `(cu status -Full).schedules`、`cu stop -Cancel` |

加 `-Elevated` 仅针对双后台中的管理员执行端。每个对象保留一条计划，新的计划会覆盖旧计划。到期时可能结束存续会话。普通 `cu stop` 遇忙仍会拒绝。所有计划仅作用于 TCM，不改变 Windows 电源状态。

**使用风险** 取消、暂停或紧急停止无法撤回已发送的输入。交易、支付和删除数据前应保留人工确认、备份及恢复手段。使用者应自行评估风险。责任限制见 [MIT 许可证](../../LICENSE)，以适用法律允许的范围为限。
