# CuaMux

[中文](#中文) · [English](#english)

## 中文

**0.5 开发中 · Windows x64**　CuaMux 让多个 AI 助手和脚本共用一台电脑。它协调同一窗口上的操作顺序，按会话管理权限，允许用户从面板或用快捷键紧急停止。项目从 TryCuaManager 迁移到 C#，旧版保留在 `v0.4.0` 标签。

### 从源码开始

安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 和 PowerShell 7。在 Windows 上退出正在运行的 CuaMux 实例，再用普通权限的 PowerShell 7 从仓库根目录运行离线检查。脚本会构建 Release 并执行测试。

```powershell
./Scripts/Test-Offline.ps1
```

构建输出位于 `Results/bin/`。默认使用模拟窗口，无需 Node.js 或桌面 Driver。先试[离线示例](Protocol/Examples/README.md#客户端离线示例)。要访问真实窗口，请按 [Windows Driver 指南](Docs/Driver.md#中文)下载、配置并验证 DLL。

[窗口与控件](Protocol/Examples/README.md#普通执行端) · [面板与托盘](Protocol/Examples/README.md#面板与托盘) · [管理员代理](Protocol/Examples/README.md#管理员代理) · [紧急停止](Protocol/Examples/README.md#紧急停止)

真实操作可能改变应用数据。建议先用空白测试窗口。全局急停默认关闭，启用后默认组合为 `Ctrl+F10`。急停能阻止后续操作，已交给应用的输入仍可能生效。

### 未来方向

以下方向尚未排期。

- **更多操作系统**　先验证 Linux 和 macOS 的窗口、辅助功能和输入能力，再评估跨平台面板。
- **更多 AI 平台**　探索向 Codex、Claude Code 等平台的指定对话推送审批请求，支持断线后继续处理。
- **审批 API**　允许受信任的外部审核方在授权范围内查询、批准或拒绝申请，保留人工接管、撤权和审计。
- **远程会话**　探索经过身份验证的加密连接，让目标设备的用户随时撤销访问。
- **可替换的执行端**　减少对单一 Driver 的依赖，明确报告各平台支持的操作，并提供脱敏诊断。

## English

**0.5 in development · Windows x64**　CuaMux lets multiple AI assistants and scripts share a desktop. It coordinates operations on the same window, manages per-session permissions and lets users stop automation from a panel or with a shortcut. This C# project succeeds TryCuaManager. The previous implementation is available at `v0.4.0`.

### Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and PowerShell 7 on Windows. Close running CuaMux instances, then run the following command from the repository root in a non-elevated PowerShell 7 session. It builds the Release configuration and runs the offline tests.

```powershell
./Scripts/Test-Offline.ps1
```

Build outputs go to `Results/bin/`. The default executor uses synthetic windows. You can try the [offline example](Protocol/Examples/README.md#english) without Node.js or a desktop driver. For real windows, follow the [Windows driver guide](Docs/Driver.md#english) to download, configure and verify the DLL.

[Windows and controls](Protocol/Examples/README.md#windows-desktop-executor) · [Panel and tray](Protocol/Examples/README.md#panel-and-tray) · [Elevated broker](Protocol/Examples/README.md#elevated-broker) · [Emergency stop](Protocol/Examples/README.md#emergency-stop)

Real actions can change application data. Start with a disposable test window. The global stop shortcut is off by default and uses `Ctrl+F10` when enabled. An emergency stop blocks subsequent operations. Input already delivered to an application may still take effect.

### Roadmap

These directions have no scheduled release dates.

- **More operating systems** — Test windows, accessibility and input on Linux and macOS before choosing a cross-platform panel.
- **AI integrations** — Route approval requests to specific conversations in clients such as Codex and Claude Code, with recovery after reconnecting.
- **Approval API** — Let trusted reviewers inspect, approve or deny requests within their assigned scope. Keep user override, revocation and audit records.
- **Remote sessions** — Explore authenticated, encrypted connections that users on the target device can revoke at any time.
- **Interchangeable executors** — Support other drivers, report capabilities per platform and provide diagnostic reports with sensitive data removed.
