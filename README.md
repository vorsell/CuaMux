# TryCuaManager

[中文](#中文) · [English](#english) · [TryCua](https://github.com/trycua/cua) · [MIT](LICENSE)

## 中文

TryCuaManager（TCM）让 PowerShell 脚本和 AI 助手通过一个本机 [TryCua](https://github.com/trycua/cua) 服务操作 Windows 窗口。

我用它在多个对话间分别管理窗口。绑定一次后，可以按名称查找控件、后台点击、截图或运行一组操作。遇到很长的结果，可以只读一页、搜索缓存或比较两次界面变化，减少传给模型的内容。

### 快速开始

需要 Windows x64、PowerShell 7.2+ 和 Node.js 24.12+（含 npm）。在项目根目录运行。首次安装会下载缺少的依赖。

实测 TryCua 组合为 SDK `@trycua/cua` **0.31.22** 和后端 `cua-spacesd` **0.19.1**。用 `cu doctor -Live` 检查本机兼容性。

```powershell
./scripts/setup.ps1
cu doctor
```

默认异步探测控件。遇到 `pending` 时，用同一上下文的 `cu info` 查看[探测结果](docs/cn/accessibility.md#能力探测)。

新开终端时执行 `Import-Module ./scripts/cu.psm1`。只运行一条命令也可以用 `./cu.ps1 help`。

本机 Codex 实测需要能运行 PowerShell 并访问 Manager 的命名管道，沙箱拦截时需授权相关命令在沙箱外运行。

### 用计算器验证后台输入

打开一个新的中文 Windows 计算器，确保只有一个同名窗口，显示为零且没有待处理的运算。保持窗口未最小化。在同一个 PowerShell 中运行以下示例，它会实际按下 `12 + 34 =`。

```powershell
$s = cu acquire -Title '计算器' -NoProbe -ErrorAction Stop
try {
    $zero = cu find -Refresh -Role static_text -Name '显示为 0' -Exact
    if ($zero.matches -ne 1) { throw 'Expected a new calculation at zero' }
    foreach ($key in '一','二','加','三','四','等于') {
        $hit = cu find -Refresh -Role button -Name $key -Exact
        if ($hit.matches -ne 1) { throw "Check button label: $key" }
        $null = cu click -Snapshot $hit.snapshotId -Id $hit.nodes[0].id -ErrorAction Stop
    }
    (cu find -Refresh -Role static_text -Name '显示为').nodes.name
} finally {
    cu release -Session $s.session | Out-Null
}
```

本机科学计算器实测读回 **显示为 46**。每次点击后都重新定位下一个按钮。若控件名称不同，用 [控件指南](docs/cn/accessibility.md#识别控件) 查本机标签。

### 使用文档

| 你想做什么 | 从这里开始 |
|---|---|
| 安装或更换依赖，排查启动失败 | [安装与配置](docs/cn/setup.md) |
| 管理会话、输入、截图和等待 | [日常操作](docs/cn/usage.md) |
| 定位控件、查看坐标、比较快照 | [无障碍树](docs/cn/accessibility.md) |
| 翻页、读取局部文本、搜索历史结果 | [结果管理](docs/cn/results.md) |
| 托盘、中英文切换、紧急停止、排队与定时关闭 | [运行管理](docs/cn/operations.md) |
| 管理权、UAC 与指定窗口提权 | [管理权与提权](docs/cn/permissions.md) |
| 编排 Workflow、调用 TypeScript、检查日志 | [进阶使用](docs/cn/advanced.md) |

### 当前局限

- 应用决定了哪些控件可读。浏览器可能只提供工具栏和标签页。TCM 不解析网页 DOM，也不提供 OCR。
- 最小化、权限差异和应用自身的输入处理都可能影响投递。可用 `cu windows -Privilege` 检查权限，收到回执后仍要核对实际结果。
- 这是个人自用项目，主要在 Windows 11 上验证。请在可控的窗口中试用，运行前检查脚本及 Workflow。

---

## English

TryCuaManager (TCM) lets PowerShell scripts and AI assistants control Windows applications through a shared local [TryCua](https://github.com/trycua/cua) service.

I use it to keep separate conversations attached to different windows. Bind a window once, then find controls by name, click in the background, take screenshots or run a workflow. Page through large results, search cached text or compare two observations to keep model input small.

### Quick start

Use Windows x64, PowerShell 7.2+ and Node.js 24.12+ with npm. Run these commands from the project root. The installer downloads missing dependencies on first use.

Tested with the `@trycua/cua` SDK **0.31.22** and the `cua-spacesd` backend **0.19.1**. Run `cu doctor -Live` to check local compatibility.

```powershell
./scripts/setup.ps1
cu doctor
```

TCM probes accessibility asynchronously by default. For `pending`, check the [probe result](docs/en/accessibility.md#capability-probes) with `cu info` in the same context.

In a new shell, run `Import-Module ./scripts/cu.psm1`. For a single command, try `./cu.ps1 help`.

In our local test, Codex needed access to PowerShell and the Manager's named pipe, which required approval to run blocked commands outside the sandbox.

### Check background input with Calculator

Open one fresh Calculator window, leave it unminimized and check that it shows zero with no pending calculation. This example presses `12 + 34 =`. It uses the Simplified Chinese labels from the tested machine. On other locales, [inspect the labels](docs/en/accessibility.md#identify-controls) and replace the title, display text and six button names first.

```powershell
$s = cu acquire -Title '计算器' -NoProbe -ErrorAction Stop
try {
    $zero = cu find -Refresh -Role static_text -Name '显示为 0' -Exact
    if ($zero.matches -ne 1) { throw 'Expected a new calculation at zero' }
    foreach ($key in '一','二','加','三','四','等于') {
        $hit = cu find -Refresh -Role button -Name $key -Exact
        if ($hit.matches -ne 1) { throw "Check button label: $key" }
        $null = cu click -Snapshot $hit.snapshotId -Id $hit.nodes[0].id -ErrorAction Stop
    }
    (cu find -Refresh -Role static_text -Name '显示为').nodes.name
} finally {
    cu release -Session $s.session | Out-Null
}
```

The scientific calculator returned **显示为 46** (“Display is 46”) in the test. Each click uses a fresh lookup for the next button.

### Documentation

| Task | Guide |
|---|---|
| Install dependencies, configure paths and diagnose startup | [Setup](docs/en/setup.md) |
| Manage sessions, send input, capture screenshots and wait | [Everyday use](docs/en/usage.md) |
| Find controls, inspect bounds and compare snapshots | [Accessibility](docs/en/accessibility.md) |
| Read pages, select a range or search a saved result | [Results](docs/en/results.md) |
| Tray, language switch, emergency stop, queue and timers | [Runtime controls](docs/en/operations.md) |
| Control leases, UAC and elevated sessions | [Management and elevation](docs/en/permissions.md) |
| Run workflows, use TypeScript and inspect logs | [Advanced usage](docs/en/advanced.md) |

### Limitations

- Applications decide which controls they expose. A browser may expose only its toolbar and tabs. TCM has no DOM or OCR engine.
- Minimized windows, privilege differences and app-specific input handling can affect delivery. Use `cu windows -Privilege` to inspect integrity levels and check the outcome in the application.
- This personal project has been tested primarily on Windows 11. Review scripts and workflows before running them on a window you control.
