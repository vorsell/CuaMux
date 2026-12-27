# 后台、服务与暂停恢复

[使用指南](../Index.md) · [English](../En/Operations.md)

**后台**管理身份、会话、队列和权限。**服务**执行桌面操作。**面板**显示和管理后台，托盘属于面板。关闭目标程序请看[窗口操作](Usage.md)。

## 切换面板

Windows 默认选择 Qt。启动方式保持独立，默认 `off`，用 `cu start -Gui window` 打开面板，已有后台可用 `cu gui show`。切换前先保存面板草稿，确认没有其他任务，再退出后台。从仓库根目录运行一次 [Build.ps1](../../Scripts/Build.ps1)。

| 目的 | 命令 |
| --- | --- |
| 构建默认面板 | 在 x64 开发者 PowerShell 7 设置 `Qt6_ROOT` 后运行 `./Scripts/Build.ps1`。也可以传 `-QtRoot`，指向包含 `lib/cmake/Qt6` 的目录。普通 PowerShell 另加 `-BuildTools` 和 `-Kits`，分别指向 MSVC 安装根和 Windows Kits/10 |
| 恢复 WinForms | `./Scripts/Build.ps1 -Panel WinForms`，无需 Qt 工具链 |
| 仅测试托管项目 | `./Scripts/Test-Offline.ps1`。与单独运行 `dotnet build` 一样，不安装或替换当前面板 |

构建成功后，后台从固定的 `Results/bin/CuaMux.Panel/release` 启动面板。上次输出保留在同级 `previous-*` 目录。配置文件沿用，重启后需重新绑定。若 `cu gui status` 返回 `PANEL_MISSING`，检查是否构建了完整面板，按上表重建。请勿将两套输出、其他 Qt 插件或测试程序放在一起。

## 先检查运行状态

```powershell
cu status | Select-Object online, simulated, executorReady, driverReady, sessions, active, queued, paused, stopped
cu doctor
cu gui status
```

这三项可在后台离线时查询。`cu doctor -Live` 会尝试唤醒已有后台的执行端并核对窗口目录，需要[运行管理权](Permissions.md)。`online` 只表示后台在线，实际桌面还要检查 `simulated=False` 和 `driverReady=True`。

| 目的 | 指令与效果 |
| --- | --- |
| 启动后台 | `cu start -Gui off` 默认不加载面板，也没有托盘。改成 `tray` 启动到托盘，`window` 直接显示面板 |
| 打开面板 | `cu gui show` 可以在后台启动后再加载面板。`cu gui requests` 打开待审列表。`cu gui view` 需要 GUI 权限，只返回授权范围内的会话和申请 |
| 收起或重新打开 | `cu gui hide` 收到托盘。双击托盘图标打开。窗口的最小化保留任务栏入口，关闭按钮收回托盘 |
| 管理面板进程 | `cu gui restart` 重启面板，`cu gui exit` 退出面板和托盘。后台、绑定和队列继续存在 |
| 释放或恢复服务 | `cu standby` 在没有绑定、预留或任务等占用时回收普通执行端，忙时返回 `BUSY`。`cu wake` 唤醒服务。后台身份保留 |

默认空闲策略为 `auto`。`start` 显式启动的后台或带面板的后台可在空闲时保留，普通执行端默认空闲 60 秒后可回收。按需启动且没有会话、任务等占用的后台也可能自动退出。

## 多个调用方操作同一窗口

同一会话串行执行。不同会话可以绑定同一窗口。同窗的非纯截图批次互斥，前台输入还共用前台锁。另一会话可并发截图，返回的图像可能只能查看。

同窗写操作投递后，后台默认继续为该身份保留 5 秒。其他身份在此期间提交写操作、`tree` 或 `probe` 可能收到 `CHAIN_BUSY`，即使加 `-Queue` 也会被拒绝。等占用结束后重新核对目标和引用。多个批次之间没有持续持有的执行锁。

## 暂停、急停与恢复

- `cu pause -Mine`、`cu resume -Mine` 只管自己的所有 Context。`-Session $s.session` 指定自己的绑定或获授权的会话。`cu pause` 或 `cu pause -All` 需要运行管理权。解除自身暂停仍受管理暂停和全局暂停约束。默认 `-Pending hold` 保留队列，`reject` 拒绝新任务，`cancel` 取消积压，`drain` 拒绝新任务并允许已有任务排空。超时继续计时。
- `-InFlight step` 默认在当前步后停止，`finish` 允许已运行批次收尾，`cancel` 请求取消。`finish` 不会清空积压。急停和撤权优先。
- `cu resume` 恢复普通调度。积压输入仍需核对后用 `cu resume -IncludeInput` 明确放行。会话级暂停需加相同 `-Session` 恢复。先看 [`tasks` 和 `history`](Results.md)。
- `cu clearQueue` 默认只清自己的未执行任务，`-Session` 或 `-All` 选择有权管理的范围。结果中的 `cancelled`、`inFlight`、`submitted` 分别描述取消数、执行中的任务和其中已投递的步骤。
- `cu emergency` 立即阻止后续投递并请求取消。已发送输入可能继续生效。默认保留管理员授权，期限继续计算。核对目标、`(cu status).stop` 和 `(cu status).execution` 后，有恢复权的调用方可用 `cu resume -Epoch (cu status).epoch` 解除客户端急停。实体键或面板触发的急停默认由用户在面板确认解除。

监听默认关闭，预设键为 Ctrl+F10。启用后检查 `(cu status).emergencyStop` 的监听就绪与覆盖情况。`consume=false` 会将按键传给前台应用。Windows 标为注入的按键不能触发急停。安全桌面或覆盖不足时不要依赖快捷键。

## 关闭或重启整个后台

`cu stop` 需要运行管理权。默认排除自己的任务，等待其他调用方的排队、暂停、执行和待审批任务，期间继续接单。没有阻塞条件时会直接开始关闭。三个独立参数仅对当前计划有效。

- `-IncludeSelf` 把自己也纳入等待。`-NoWaitForOthers` 排除其他调用方。
- `-RejectNewTasks` 停止接单。提交者会收到 `SHUTDOWN_PENDING` 和计划编号。仍可查询、审批、释放和撤销计划。
- `cu stop -Now` 请求立即关闭，可能中断其他会话。`cu stop -Cancel` 取消准备中的关闭计划。用 `(cu status).shutdownPlan` 查看编号、范围和阻塞原因。准备关闭和立即关闭可分别配置[审批](Permissions.md#普通动作审批)。

以下计时条件与等待范围一起生效。

| 何时关闭 | 命令 |
| --- | --- |
| 1 小时后 | `cu stop -AfterSeconds 3600` |
| 指定未来时间 | `cu stop -At (Get-Date).AddHours(1)`。已过去的时间会被拒绝 |
| 连续空闲 1 小时 | `cu stop -IdleSeconds 3600`。空闲时仍可能有绑定 |
| 等待范围内的会话和预留结束 | `cu stop -WhenNoSessions`。加 `-IncludeSelf` 包含自己的绑定和预留 |
| 查看或取消计划 | `cu status` 查看 `shutdownAt`、`whenNoSessions`、`idleDeadline`。`cu stop -Cancel` 撤销计划 |

`cu restart -Epoch (cu status).epoch -ConfirmAction` 校验代次和忙碌状态后重启整个后台。新实例不继承身份、会话、任务、计划和授权。重连时 `cu start -Reset`，重新选择目标。

## 配置何时生效

面板「应用」只调整本次可变的运行值。「保存」写入 `Config/Manager.local.json`。`cu reload` 需要运行管理权。使用分组授权时，所有与运行值不同的可变项还需要对应的应用权。仅用户可修改的运行项发生变化时，重载会整批拒绝。`restartRequired` 表示仍有项目要重启后台。`cu config` 显示运行值与来源，敏感路径会隐藏。

设置按页签维护草稿，页签数字表示本页待处理项。应用、保存和重新读取只提交或清理当前页。权限组有单独的保存和影响预览。授予对话的设置权限见[设置与权限组](Permissions.md#设置与权限组)。

快捷键可以运行时切换，先松开组合键。租期等设置影响后续新会话。Driver 路径和日志目录需要重启后台。默认日志在 `Logs/` 的实例子目录，截图在独立的 `Screenshots/`，目录支持项目根目录相对路径或绝对路径。
