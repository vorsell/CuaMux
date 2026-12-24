# CuaMux

[中文](#中文) · [English](#english) · [使用指南 / Guides](Docs/Index.md)

## 中文

**0.5.2-dev · Windows x64**　CuaMux 让多个 AI 助手和脚本共用一台 Windows 桌面。每个会话绑定一个窗口，可以按截图坐标或无障碍控件操作。后台协调同窗输入，用户可以在面板分配权限、审批请求、暂停或紧急停止操作。

### 从源码开始

安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 和 PowerShell 7。退出正在运行的 CuaMux 实例，在仓库根目录打开普通权限的 PowerShell 7，构建 Release、运行离线检查并查看命令。

```powershell
./Scripts/Test-Offline.ps1
Import-Module ./Scripts/Cu.psm1
Invoke-CuaMux version
Invoke-CuaMux help
```

- **试用模拟窗口**　构建输出在 `Results/bin/`。默认使用模拟执行端，无需 Node.js 或 Driver。用[离线示例](Protocol/Examples/README.md#客户端离线示例)体验绑定、读取控件和释放会话。
- **操作真实窗口**　按 [Driver 指南](Docs/Driver.md#中文)配置 **TryCua Driver 0.76.8**。在[首次运行](Docs/Cn/Usage.md#首次运行)中确认 `simulated=False` 和 `driverReady=True`，再绑定空白测试窗口。

[截图与输入](Docs/Cn/Input.md) · [控件树](Docs/Cn/Accessibility.md) · [任务与结果](Docs/Cn/Results.md) · [后台与面板](Docs/Cn/Operations.md) · [权限与审批](Docs/Cn/Permissions.md) · [已知限制](Docs/Cn/Limitations.md)

后台点击返回 `dispatch=sent` 只表示已投递。请通过新截图或控件状态确认效果。全局急停快捷键默认关闭，启用后默认使用 `Ctrl+F10`。急停会阻止后续操作，已投递的输入仍可能生效。

**从 TryCuaManager 0.4 迁移**　旧版保留在 `v0.4.0` 标签。请在新终端加载 C# 版的 PowerShell 模块并重新绑定窗口。旧脚本中的 `move` 需按用途改为 `movePointer` 或 `moveWindow`，截图数据改用 `$pic.base64`。

### 未来方向

以下方向尚未排期。

- **更多操作系统**　先验证 Linux 和 macOS 的窗口、辅助功能和输入能力，再评估跨平台面板。
- **更多 AI 平台**　探索向 Codex、Claude Code 等平台的指定对话推送审批请求，支持断线后继续处理。
- **审批 API**　允许受信任的外部审核方在授权范围内查询、批准或拒绝申请，保留人工接管、撤权和审计。
- **远程会话**　探索经过身份验证的加密连接，让目标设备的用户随时撤销访问。
- **可替换的执行端**　减少对单一 Driver 的依赖，明确报告各平台支持的操作，并提供脱敏诊断。

## English

**0.5.2-dev · Windows x64**　CuaMux lets AI assistants and scripts share a Windows desktop. Each session binds to one window and can act on screenshot coordinates or accessibility controls. The Manager coordinates input to the same window. Use the panel to grant permissions, review requests, pause work or trigger an emergency stop.

### Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and PowerShell 7. Close running CuaMux instances. From the repository root in a non-elevated PowerShell 7 session, build Release, run the offline tests and check the available commands.

```powershell
./Scripts/Test-Offline.ps1
Import-Module ./Scripts/Cu.psm1
Invoke-CuaMux version
Invoke-CuaMux help
```

- **Try a simulated window.** Build outputs go to `Results/bin/`. The default mock executor requires neither Node.js nor a desktop driver. Follow the [offline example](Protocol/Examples/README.md#客户端离线示例) to bind a window, inspect controls and release the session.
- **Control a real window.** Follow the [driver guide](Docs/Driver.md#english) to install **TryCua Driver 0.76.8**. Complete the [first run checks](Docs/En/Usage.md#first-run) and verify `simulated=False` and `driverReady=True` before binding a disposable test window.

[Capture and input](Docs/En/Input.md) · [Accessibility](Docs/En/Accessibility.md) · [Tasks and results](Docs/En/Results.md) · [Manager and panel](Docs/En/Operations.md) · [Permissions](Docs/En/Permissions.md) · [Known limits](Docs/En/Limitations.md)

For background clicks, `dispatch=sent` confirms delivery only. Check a fresh screenshot or control state to verify the effect. The global stop shortcut is off by default and uses `Ctrl+F10` when enabled. An emergency stop blocks later steps. Input already sent may still take effect.

**Migrating from TryCuaManager 0.4**　The previous version is available at `v0.4.0`. Load the PowerShell module for the C# implementation in a new terminal and bind the window again. Replace `move` in old scripts with `movePointer` or `moveWindow` as appropriate. Read screenshot data from `$pic.base64`.

### Roadmap

These directions have no scheduled release dates.

- **More operating systems** — Test windows, accessibility and input on Linux and macOS before choosing a cross-platform panel.
- **AI integrations** — Route approval requests to specific conversations in clients such as Codex and Claude Code, with recovery after reconnecting.
- **Approval API** — Let trusted reviewers inspect, approve or deny requests within their assigned scope. Keep user override, revocation and audit records.
- **Remote sessions** — Explore authenticated, encrypted connections that users on the target device can revoke at any time.
- **Interchangeable executors** — Support other drivers, report capabilities per platform and provide diagnostic reports with sensitive data removed.
