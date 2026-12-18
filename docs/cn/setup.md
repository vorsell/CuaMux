# 安装与配置

[返回首页](../../README.md#中文) · [English](../en/setup.md)

[第一次运行](#第一次运行) · [本机配置](#本机配置) · [检查服务](#检查服务) · [启动排查](#启动排查)

## 第一次运行

在 Windows x64 上安装 PowerShell 7.2 或更高版本、Node.js 24.12 或更高版本及 npm。用 `pwsh` 打开项目根目录。TCM 直接执行 TypeScript 源码，无需先构建 `dist/`。

```powershell
./scripts/setup.ps1
cu version
cu doctor -Json
```

[初始化脚本](../../scripts/setup.ps1) 在项目没有 `node_modules/` 时执行 `npm ci --ignore-scripts`，安装 Koffi 等依赖。接着查找已有 Node.js 和 SDK，再按需安装下列组件。

| 组件 | 实测版本 | 默认安装位置 |
|---|---|---|
| `@trycua/cua` | 0.31.22 | `tools/sdk/node_modules/@trycua/cua/dist/index.js` |
| [cua-spacesd](https://github.com/trycua/cua/releases/tag/cua-spacesd-v0.19.1) | 0.19.1，Windows x64 | `tools/cua-spacesd.exe` |

SDK 查找顺序为项目依赖、`tools/sdk`、Node.js 所在目录、用户 npm 目录、`cua.cmd` 所在目录。自动下载只针对默认路径。脚本使用 npm 官方源，在下载的可执行文件通过 SHA256 核验后才放入默认位置。自备其他版本时同时指定文件路径和来自可信发布渠道的摘要。

- 需要代理时用 `./scripts/setup.ps1 -Proxy $env:HTTPS_PROXY`，前提是该变量包含有效的代理 URL。也可单独设置 `TCM_SETUP_PROXY`。不要将个人代理写入仓库。
- 已备齐依赖时用 `./scripts/setup.ps1 -Offline`。离线模式会检查文件，不会下载或创建本地配置。
- 初始化会在当前 PowerShell 导入 `cu`。换终端后执行 `Import-Module ./scripts/cu.psm1`。运行 `npm run setup` 时别名留在子进程中。

## 本机配置

优先级从高到低为环境变量、`config/user.local.json`、[默认配置](../../config/default.json)。在线初始化会在本地文件缺失时复制[示例](../../config/example.local.json)。可以只写需要覆盖的字段，嵌套对象按字段合并。保留 JSON 类型和字段大小写。

```json
{
  "spacesd": "./tools/cua-spacesd.exe",
  "screenshotDir": "./screenshots",
  "results": { "pageChars": 4000 },
  "accessibility": {
    "probeMode": "async",
    "probeWaitMs": 200,
    "probeTimeoutMs": 1500,
    "firstProbeTimeoutMs": 3000,
    "asyncProbeTimeoutMs": 8000
  }
}
```

从 0.2 升级时，请删除本机配置中的 `probeOnAcquire`。如需保留同步行为，设置 `probeMode` 为 `sync`，关闭自动探测则设为 `off`。配置不会自动改写。详见[能力探测](accessibility.md#能力探测)。

| 配置项 | 环境变量 |
|---|---|
| `node` | `TCM_NODE` |
| `sdk` | `TCM_SDK` |
| `spacesd` | `TCM_SPACESD` |
| `sha256` | `TCM_SHA256` |
| `cuaLogs` | `TCM_CUA_LOGS` |
| `port` | `TCM_PORT` |
| `screenshotDir` | `TCM_SCREENSHOT_DIR` |
| `results.pageChars` | `TCM_PAGE_CHARS` |

配置内的相对路径以项目根目录为准。`node` 指向 `node.exe`，`sdk` 指向 JavaScript 入口。`port` 默认 3211，仅供本机后端。`cu config` 查看本次调用解析的配置。更改服务配置后先用 `cu sessions -All` 检查是否还有任务，空闲时用 `cu stop`，下次绑定会加载新值。

## 检查服务

```powershell
cu config
cu status
cu doctor -Live -Json
(cu status).compatibility
```

普通 `doctor` 检查 Node 版本、SDK 文件、原生模块和后端摘要，不主动启动服务。`manager=offline` 或 `standby` 时 `compatibility=null` 正常。`portBusy=null` 表示没有取得监听信息。`-Live` 按需唤醒 TC 并检查组件，不绑定窗口或发送输入。`backend.lastError` 保留最近一次后台失败信息，成功唤醒后清除。

- `sdkVersion` 指磁盘版本，`compatibility.sdkVersion` 指已加载版本。`rpc.missing` 列出缺少的方法，`disabled` 列出被禁用的接口。
- `ok` 表示清单与能力检查通过，`partial` 表示信息不全，`degraded` 表示明确有功能缺失。仍需在具体应用中验证。`background_input=false` 时后台投递被拒绝。
- 默认启动预算 14 秒。拿到启动互斥锁后，启动进程、连接和能力检查共用截止时间。普通请求和单次 RPC 默认分别为 60 秒、8 秒。

## 启动排查

| 现象 | 检查 |
|---|---|
| `NODE_NOT_FOUND`、`SDK_NOT_FOUND` | 用 `cu config` 确认路径是否指向实际文件，检查环境变量覆盖。 |
| `INCOMPLETE_DEPENDENCIES` | 服务空闲后停止，再执行 `npm ci --ignore-scripts`。该操作会重建项目依赖目录。 |
| `UNEXPECTED_SPACESD_BINARY` | 核对文件来源、架构、版本和公布的 SHA256，保留校验。 |
| `START_TIMEOUT`、`START_FAILED` | 查看 `details.stage`、`attempts` 和 `lastCode`，定位启动、校验、SDK 加载、连接或能力检查。 |
| `PORT_IN_USE`、`START_BUSY` | 检查本机端口或等待另一启动任务完成。 |
| `SDK_INCOMPATIBLE`、`PROTOCOL_INCOMPATIBLE`、`BACKEND_INCOMPATIBLE` | 核对 SDK、后端版本、协议主版本和窗口能力。 |
| `IPC_ACCESS_DENIED` | 核对当前用户、调用环境的沙箱和命名管道权限，再用 `cu status` 验证。 |

下一步看[会话和窗口](usage.md)或[日志诊断](advanced.md#日志与排查)。
