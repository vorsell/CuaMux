# 启动、找窗口与续接会话

[使用指南](../Index.md) · [English](../En/Usage.md)

## 首次运行

在 Windows x64 上使用普通权限的 PowerShell 7。按[构建说明](../../README.md#从源码开始)生成 Release，再按 [Driver 指南](../Driver.md#中文)配置实际桌面。以下命令均在仓库根目录运行。

```powershell
Import-Module ./Scripts/Cu.psm1
Get-Command cu -All
Invoke-CuaMux version
Invoke-CuaMux start -Gui off
Invoke-CuaMux wake
Invoke-CuaMux status
```

若其他模块也占用 `cu`，把下面示例的 `cu` 换成 `Invoke-CuaMux`。`cu help` 和 `cu version` 只读本机。`start` 显式保持后台运行，`wake` 唤醒执行端并需要运行管理权。`-Gui off` 仅控制启动时是否加载面板。

在 `status` 中确认 `online=True`、`simulated=False`、`executorReady=True`、`driverReady=True`。未配置 Driver 时默认使用模拟执行端。`simulated=True` 时只能验证流程，无法控制真实窗口。

## 绑定一个已打开的普通窗口

先打开一个可以测试的空白窗口。按列表中的完整标题和进程号筛选，遇到多个匹配项时直接按窗口 ID 选择。以下步骤只读窗口信息。

```powershell
cu windows | Select-Object id, title, @{n='PID';e={$_.details.pid}}, @{n='Privilege';e={$_.details.privilege}}
$title = Read-Host 'Exact window title'
$targetPid = [int](Read-Host 'Window PID')
$w = cu waitWindow -Title $title -ProcessId $targetPid -TimeoutMs 5000
$s = cu acquire -WindowId $w.id -ProcessId $targetPid -ProbeMode off
cu info | Select-Object session, target, details, accessibility
```

- `windows` 列出可见目标。`cu windows editor` 按标题片段、应用名或窗口 ID 筛选。`-Title` 要求标题完全匹配。大列表可能[自动分页](Results.md)。
- `waitWindow` 默认等待唯一、未最小化的窗口，存在多个匹配时拒绝。`-AllowMinimized` 可放宽单次查询，`wait.requireNotMinimized` 调整默认值。已有绑定可用 `cu waitWindow -Session $s.session -Visible` 等待窗口与任意屏幕相交。这不保证窗口未被遮挡或已获得焦点。取得 ID 后用 `cu acquire -WindowId $w.id` 绑定。
- `info` 中的 `target` 是窗口 ID，`session` 是绑定编号。先核对 `details.pid`、`privilege`、`bounds`、`state` 和 `focused`，再按需[截图或操作](Input.md)。结束后运行 `cu release -Session $s.session`。释放绑定会保留目标窗口。

## 身份和多窗口

| 情况 | 用法与行为 |
| --- | --- |
| 核对调用方 | `cu owner` 显示来源和摘要。顺序为 `-Owner`、`CUAMUX_OWNER`、`CODEX_THREAD_ID`、当前 shell。`-Name` 仅改显示名。同名不会取得已有凭证 |
| 一人多窗 | 每个身份的每个 `-Context` 只有一个绑定或预留。默认 `default`。第二个窗口使用 `cu acquire -WindowId $otherId -Context second`，后续同样传 `-Context second` |
| 列出或续期 | `cu sessions` 查看自己的绑定和预留，`-All` 需对应读取权限。`cu heartbeat` 按原租期续期，默认 900 秒。`cu heartbeat -LeaseSeconds 900` 可同时修改租期，范围 1 至 86400 秒 |
| 先占一个会话编号 | 在空闲 Context 执行 `$r = cu reserve`，再 `cu bind -Session $r.session -WindowId $w.id`。成功后编号不变 |
| 改绑另一扇窗 | `cu rebind -Session $s.session -WindowId $otherId -ConfirmAction` 要求没有排队和在途任务。使用返回的新会话编号，原截图、控件引用和旧交接文件失效 |
| 释放 | `cu release` 释放当前绑定或预留，`cu release -All` 释放自己所有 Context 的绑定和预留 |

### 交给另一个 PowerShell 进程

Windows 默认 `identity.resumeMode=automatic`。同一登录会话的新 PowerShell 进程导入模块后，先用原 Owner、Context 执行 `cu info`。模块会从 `Results/Identities` 读取受 DPAPI 保护的绑定记录。`-NoResume` 跳过本次自动续接。`manual` 模式使用下面的显式交接。`shared` 模式允许同名调用方用 `cu info -Shared -Session $s.session` 新建独立普通绑定，不授予原对话的权限。

交接成功后旧客户端凭证失效。默认 `identity.revokePrivilegedOnResume=true` 撤销高级授权，关闭该选项也只保留经过复核的有效授权。普通命令重新连接管道不会触发交接。要手动交接，在原进程内导出到新文件。

```powershell
$file = Join-Path $env:TEMP "cuamux-$([guid]::NewGuid()).identity"
cu identity -ExportTo $file
```

在另一进程导入同一个模块，把 `$file` 设为同一路径，使用 `cu info -IdentityFile $file`。后续支持续接的调用也要传该参数，例如 `cu shot -IdentityFile $file`。文件绑定原后台实例、身份、Context 和会话，使用当前 Windows 用户的 DPAPI 保护。只交给可信进程，用后删除，勿放入日志或版本库。后台重启后用 `cu start -Reset` 重新绑定。

一次交接只允许原文件在一个新进程中兑换。后续再交接须重新导出。同一系统账户下的另一个进程可能也能读取该文件，Owner 或对话名本身不能证明身份。

## 改变窗口或启动应用

- `cu activate` 尝试让已绑定窗口获得前台焦点。通过 `(cu info).details.focused` 确认结果。`cu minimize`、`cu maximize` 和 `cu restore` 分别最小化、最大化和还原。
- `cu moveWindow -X 80 -Y 60` 移动窗口，`cu resize -Width 960 -Height 720` 调整大小。移动鼠标用 `movePointer`。PowerShell 拒绝含义不明的 `move`。
- `cu close` 默认走[二阶段审批](Permissions.md#普通动作审批)。建议在初次申请和批准后重发时都指定 `-WindowId $s.target -ProcessId $s.details.pid`。应用仍可能要求保存或拒绝关闭。只结束绑定用 `cu release`。
- 启动程序需普通后台已运行、真实执行端和运行管理权。由本机用户在 `Config/Applications.local.json` 登记固定别名，如 `{"editor":{"file":"D:/Apps/Editor.exe","arguments":[]}}`，路径替换为本机实际程序。

```powershell
cu launch editor -ConfirmAction -TimeoutMs 15000
```

`launch` 只等新进程自己的普通权限窗口，允许附加 `-Title`，成功后仍需 `acquire`。若失败详情有 `started=true`，先查新 PID 和窗口，避免重复启动。
