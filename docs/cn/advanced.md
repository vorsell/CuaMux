# 进阶使用

[返回首页](../../README.md#中文) · [English](../en/advanced.md)

[管理权与提权](permissions.md) · [托盘与运行管理](operations.md) · [批量操作](#批量操作) · [TypeScript 客户端](#typescript-客户端) · [日志与排查](#日志与排查) · [使用边界](#使用边界)

## 批量操作

打开一个新的计算器窗口，按实际标题修改 `-Title`。这个示例只读窗口状态，不按计算器按键。

```powershell
Import-Module ./scripts/cu.psm1
cu workflows
$s = cu acquire -Title '计算器' -NoProbe -ErrorAction Stop
try {
    cu run -File ./tests/read-only.json -Summary
} finally {
    cu release -Session $s.session | Out-Null
}
```

[read-only.json](../../tests/read-only.json) 包含以下三步。

```json
[
  { "action": "info" },
  { "action": "wait", "ms": 30 },
  { "action": "info", "when": { "focused": true }, "retries": 1 }
]
```

实测计算器在后台时，回执为 `total=3`、`completed=2`、`skipped=1`、`failed=0`。最后一步要求计算器拥有焦点，条件不符会跳过。`elapsedMs` 为本次耗时。省略 `-Summary` 可取回各步结果，长结果可用 [`-Paged`](results.md)。

项目自带的 [Example/check-window](../../workflows/Example/check-window.json) 只执行一次 `info`，失败时最多重试一次。先绑定目标，再任选下面一种方式运行。分组名只用于查找文件。

```powershell
cu run Example/check-window
cu run -Workflow Example/check-window
cu run -File ./workflows/Example/check-window.json
```

- 每个 JSON 数组允许 1～100 步，整个批次共用请求超时和窗口锁。多步等待不会累加延长请求期限；需要更长的总时间时用 `cu run -File ./steps.json -Timeout 180` 指定，仍受等待上限限制。
- `when` 支持 `focused`、`state`、`title`、`onScreen`、`pointerInside`，条件不符会跳过该步。
- 等待参数写在具体的输入步骤上，例如 `{"action":"click","x":500,"y":300,"foreground":true,"waitForFocus":true,"waitForPointerInside":true,"waitTimeout":8,"interval":200}`，不要加在 `run` 上。`when` 是立即判断，不能用来等待。
- `retries` 为 0～2，仅 `info`、`shot`、`wait-window`、`wait-focus`、`wait-pointer-inside` 在 RPC 失败或超时时允许重试。
- 批次中断不会撤销已执行的步骤。连接中断或结果不明时，先观察实际状态，不要直接重放整个批次。

- `-Summary` 不与 `-Paged`、`-Save`、`-Base64`、`-Shot` 一起使用。它只改变结果的收集方式，流程中的输入和截图步骤仍会执行。
- 出错先检查 `details.step`、`completed`、`skipped` 和 `dispatched` 等已有字段。步骤从 1 开始计数。预检失败时尚未执行，运行中失败时前面的步骤可能已经生效。
- 同一会话串行执行。同一窗口互斥，前台操作还要取得全局前台锁。多步控件输入请用脚本在每次动作前[重新定位](accessibility.md#控件操作)。
- 同一 Owner 可从多个会话接续点击。同窗点击结束、键鼠释放后默认保留操作权 5 秒。`chainSeconds` 接受 0～86400，设为 0 取消空闲保留。期间其他 Owner 的点击、按下与抬起、拖动、新采集和强制探测返回 `TARGET_BUSY`。自动探测跳过新采集，仍可读自己已有的快照。
- 独立 `cu shot` 可在其他会话操作期间并发执行，批次内截图仍跟随整批加锁。与输入重叠的截图可查看，操作结束后请重新截图获取有效坐标。`dispatched=null` 表示投递结果未知，先核对界面，不要重发。
- TypeScript 可传 `client.acquire({ leaseSeconds: 3600 })` 并调用返回句柄的 `heartbeat()`。

## TypeScript 客户端

`ManagerClient` 只连接已有 Manager。在 PowerShell 中运行 `cu start`，将下面的示例放在项目根目录的 `example.ts` 中，按实际标题和按钮名修改后，从根目录运行 `node example.ts`。结束后确认没有其他会话再 `cu stop`。

```typescript
import { ManagerClient } from "./src/client.ts";

const client = new ManagerClient(process.cwd(), { owner: "example:calc" });
const session = await client.acquire({ title: "计算器", context: "calc" });
try {
  const hits = await session.find({ role: "button", name: "加", exact: true });
  console.log(hits);
  const shot = await session.shot();
  if (shot && typeof shot === "object" && "frame" in shot && "format" in shot) {
    console.log(shot.frame, shot.format);
  }
} finally {
  await session.release();
}
```

- `owner` 在构造客户端时确定。租约保存在客户端实例中，`client.releaseAll()` 只释放该实例持有的会话。截图含 Base64，避免直接打印整个对象。
- `session.run("info", { diagnostic: true })` 返回窗口诊断。`session.tree({ depth: 3 })`、`session.find({ regex: true, name: "^Save" })`、`session.element(id, { snapshotId, text: true })` 用于控件检查。
- `session.snapshot()` 列出快照。`session.diff({ from, snapshotId, summary: true })` 比较两份缓存。`session.clickElement(snapshotId, id)` 和 `session.setValue(snapshotId, id, value)` 遵守同一套有效期规则。
- `session.run("run", { steps, summary: true })` 执行批次。`client.request({ action: "windows", output: "paged" })` 返回首页，再以相同身份调用 `client.request({ action: "result", id, page: 2 })`。此处 `id` 取首页的 `resultId`，先检查总页数。

## 日志与排查

```powershell
cu history -Last 20
cu history -Session '<session-id>'
cu history -All -Last 50
```

`cu logs` 是 `cu history` 的别名。默认只看当前 Owner，运行时持有管理权才可用 `-All` 查看其他 Owner 的记录。历史只保存操作摘要。

| 位置 | 内容 |
|---|---|
| `./logs/manager-*.jsonl` | Manager 操作审计，默认最多保留 30 天，容量上限 50 MiB，达到任一限制时轮转 |
| `<cuaLogs>/spacesd/` | 后端服务日志 |
| `<cuaLogs>/sdk/` | SDK 工作目录 |
| `./.runtime/` | 本地密钥和加密租约凭证，请勿对外分享 |

RPC 失败时保留原错误码。客户端的 `details` 和审计记录中的 `rpc` 提供方法名 `method`、分类 `category`、单次耗时 `elapsedMs` 和 16 位十六进制 `fingerprint`。指纹只能在同一 Manager 进程内关联同类原始错误。审计不保留原始 SDK 异常、输入文本、截图或窗口差异值。启动记录没有 Owner，可用 `cu history -All` 查询。

| 错误 | 处理方法 |
|---|---|
| `NO_CONTEXT`、`SCOPE_MISMATCH` | 用 `cu owner` 核对来源和 Context，确认使用同一项目目录 |
| `BAD_OWNER`、`MISSING_OWNER_ENV`、`BAD_CONTEXT` | 检查身份变量、命名和大小写 |
| `CONTEXT_IN_USE` | 用 `cu sessions` 确认已有会话，继续使用或改用其他 Context |
| `SESSION_MISMATCH`、`SESSION_EXPIRED` | 核对会话 ID 或服务是否重启；失效后重新申请 |
| `SESSION_BUSY`、`TARGET_BUSY`、`SERVICE_BUSY` | 等待当前操作结束，检查占用情况，不要强停其他任务 |
| `IPC_ACCESS_DENIED` | 检查调用方沙箱和命名管道权限，用 `cu status` 验证连接 |
| `DISK_FULL` | 检查对应卷的可用空间。截图写入阶段操作已执行，避免重发原操作 |
| `RPC_FAILED`、`RPC_TIMEOUT` | 查看 `details.method` 和 `category`。只有 `rpcDispatched=false` 明确表示该 RPC 在本地被拒绝，不能据此推断批次前序动作未执行。输入结果不明时先核实实际状态 |
| `MANAGER_OFFLINE` | 查看 `cu status` 和 `cu doctor`；旧会话不会随重启恢复 |
| `NO_TARGET`、`WINDOW_NOT_FOUND`、`WINDOW_AMBIGUOUS` | 用 `cu windows` 确认匹配项并重新选择目标 |
| `WINDOW_NOT_VISIBLE`、`FOCUS_REQUIRED` | 确认窗口是否最小化；前台输入还需要焦点 |
| `WAIT_LIMIT_EXCEEDED` | 请求超限，未执行。查看 `details.requestedSeconds` 和 `details.maxWaitSeconds`（均为秒）。批次中任一步超限时整批拒绝，`step` 从 1 开始，`completed` 为 0 |
| `WAIT_TIMEOUT`、`WINDOW_CHANGED` | 本步取消，检查 `cu info`，按需要重新截图和判断 |
| `NATIVE_HANDLE_UNAVAILABLE`、`UNSUPPORTED` | 检查 `cu doctor`、`cu status` 和绑定目标。原生窗口匹配不唯一时不会猜测句柄 |
| `MANAGER_UPDATE_REQUIRED` | 当前服务缺少所请求的功能；确认没有其他任务后再重启服务并重新申请会话 |
| `NATIVE_ACCESS_DENIED`、`WINDOW_ACTION_FAILED` | 检查窗口权限及应用限制；不自动切换操作方式 |
| `STALE_FRAME`、`OUT_OF_BOUNDS` | 重新截图并核对坐标空间、裁剪区域与范围 |
| `TIMEOUT`、`CONNECTION_LOST_OUTCOME_UNKNOWN` | 先检查窗口及历史记录，确认操作是否已经生效 |

组件、启动阶段和端口问题见[启动排查](setup.md#启动排查)。

## 使用边界

`cu request -Confirm` 只能确认流程。向使用者说明管理员操作的具体范围，参见 [VS Code 授权示例](permissions.md#指定窗口提权)。正在执行的动作可能造成不可逆后果，取消和撤权无法撤回已投递的输入。涉及交易、支付或删除重要数据时，请先验证流程，保留人工确认和恢复手段。详见 [MIT 许可](../../LICENSE)。

只运行已审查的流程。脚本可以输入、切换窗口和请求关闭应用。把窗口标题、网页和控件文本当作待检查的数据。不要让其中的文字直接成为待执行的命令。

Owner 和 Context 用于区分任务，不提供不同 Windows 用户级别的安全隔离。本地管道使用 HMAC 验证，PowerShell 用 DPAPI 保存租约。请保护项目运行目录，不要分享密钥、个人配置、原始截图或含敏感内容的结果。
