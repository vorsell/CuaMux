# CuaMux 0.5.2-dev · 使用指南 / Guides

[Linux 后台与 Qt 试用](Linux.md) · [Linux Manager and Qt](Linux.md#english)

从源码运行请先看 [Windows Driver](Driver.md)。以下命令使用项目根目录下的 PowerShell 7 模块。首次连接请先确认执行端类型和目标窗口。

For desktop control, follow the [Windows Driver guide](Driver.md#english). The examples use PowerShell 7 from the repository root. Check the executor and the target window before sending input.

| 简体中文 | English | 入口 / Commands |
| --- | --- | --- |
| [启动、找窗口与续接会话](Cn/Usage.md) | [Start, select a window and reconnect](En/Usage.md) | `windows` · `acquire` · `info` · `identity` · `release` |
| [截图、输入、等待与批次](Cn/Input.md) | [Screenshots, input, waits and batches](En/Input.md) | `shot` · `click` · `press` · `waitStable` · `run` |
| [读取、查找与操作控件](Cn/Accessibility.md) | [Inspect, find and operate controls](En/Accessibility.md) | `tree` · `find` · `element` · `diff` |
| [分页、搜索与任务回执](Cn/Results.md) | [Pages, search and task receipts](En/Results.md) | `result` · `task` · `history` · `clearQueue` |
| [后台、服务与暂停恢复](Cn/Operations.md) | [Manager, services and stopping work](En/Operations.md) | `gui` · `pause` · `emergency` · `standby` · `stop` |
| [权限、审批与管理员操作](Cn/Permissions.md) | [Permissions, approval and elevation](En/Permissions.md) | `settings` · `assist` · `request` · `confirm` · `review` · `revoke` |
| [添加面板翻译](Languages.md) | [Add a panel language](Languages.md#english) | `Test-Languages.ps1` |
| [已知限制](Cn/Limitations.md) | [Known limitations](En/Limitations.md) | Windows x64 · [Driver 0.87.0](Driver.md) |

[本机协议与消息样例 / Local protocol and message examples](../Protocol/Examples/README.md)
