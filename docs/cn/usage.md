# 日常操作

[返回首页](../../README.md#中文) · [English](../en/usage.md)

[先读一个窗口](#先读一个窗口) · [会话与跨进程使用](#会话与跨进程使用) · [服务生命周期](#服务生命周期) · [窗口选择与管理](#窗口选择与管理) · [截图与坐标](#截图与坐标) · [输入与等待](#输入与等待)

## 先读一个窗口

完成[安装](setup.md)后，只打开一个空白记事本窗口，保持未最小化。在项目根目录执行这段只读示例。它会读取窗口状态、获取一张内存截图并执行[示例流程](../../tests/read-only.json)。最后释放会话，记事本仍然打开。

```powershell
Import-Module ./scripts/cu.psm1
cu windows Notepad
$s = cu acquire Notepad -Context notes -NoProbe -ErrorAction Stop
try {
    cu info -Context notes
    $pic = cu shot -Context notes
    $pic.frame.id
    cu run -Context notes -File ./tests/read-only.json -Summary
} finally {
    cu release -Context notes -Session $s.session | Out-Null
}
```

下文是独立示例。需要绑定窗口的命令默认使用 `default`，可先运行一次 `$s = cu acquire Notepad`，结束时用 `cu release -Session $s.session`。同一会话内按顺序操作。

## 会话与跨进程使用

| 名称 | 含义 | 例子 |
|---|---|---|
| Owner | 谁在执行任务，由调用端提供或自动推断 | 一个 AI 对话或独立脚本的稳定标识 |
| Context | 该调用者给控制任务起的名字 | `main`、`editor` |
| Session | Manager 为任务创建的运行中会话 | 随机 ID |
| Target | 当前会话绑定的窗口，最多一个 | 某个应用的主窗口 |
| Lease | 调用者持有的会话使用权，有效期内可以续期 | 默认 15 分钟 |

**Owner 的来源**

一般不用。`cu owner` 显示身份来源、Owner 摘要和当前 Context。按以下优先级选取第一个已指定的来源。

1. PowerShell 的 `-Owner` 或 TypeScript 的 `ManagerClient` 构造参数 `owner`。
2. 环境变量 `TCM_OWNER`。
3. `TCM_OWNER_ENV` 指向的环境变量的值。
4. `CODEX_THREAD_ID`，在提供此变量的 Codex 环境中自动使用。
5. 当前进程的临时标识，换进程就会变化。

其他调用工具也可提供任务标识。

```powershell
$env:MY_TASK_ID = 'agent:task-42'
$env:TCM_OWNER_ENV = 'MY_TASK_ID'
cu owner
```

`MY_TASK_ID` 只是示例。显式指定的来源为空或无效时会报错。Owner 区分大小写，不能是空白、包含控制字符或超过 512 个字符。它用于区分任务。不要传入密钥，也不要把 `cu owner` 显示的摘要当作原始 Owner。

Context 依次取 `-Context`、`TCM_CONTEXT`、`default`，区分大小写，允许 1～100 个英文字母、数字、下划线或短横线。同一 Owner 不能重复申请有效的同名 Context。多个窗口分别使用 `-Context notes`、`-Context calc` 等名称。

跨进程时，在第一个 PowerShell 中设置稳定的 Owner 并申请会话。

```powershell
Import-Module ./scripts/cu.psm1
$env:TCM_OWNER = 'manual:notes-42'
cu acquire Notepad -Context notes
```

第二个终端使用同一 Windows 用户、项目目录、Owner 和 Context，直接继续。任一方释放都会结束该会话。

```powershell
Import-Module ./scripts/cu.psm1
$env:TCM_OWNER = 'manual:notes-42'
cu info -Context notes
cu heartbeat -Context notes
cu release -Context notes
```

## 服务生命周期

运行中的 Manager 要求管理者才能使用 `cu sessions -All` 和 `cu history -All`。已有管理者时，停止和重启也由其执行。用 `cu control -Status` 查看自己是否持有管理权。详见[管理权与提权](permissions.md)。

| 命令 | 用途 |
|---|---|
| `cu version`、`cu config` | 查看项目版本、当前配置 |
| `cu status` | 查看服务状态、启动预算和缓存的兼容性报告，不主动启动服务 |
| `cu start` | 唤醒 TC 并固定 Manager，空闲行为见下表 |
| `cu stop`、`cu restart` | 停止或重启；有活跃会话或其他请求时会拒绝 |
| `cu sessions`、`cu sessions -All` | 查看当前 Owner 或所有 Owner 的会话 |
| `cu heartbeat` | 为当前会话续期 |
| `cu release` | 释放当前 Context 对应的会话 |
| `cu release -All` | 仅释放当前 Owner 在本项目持有匹配凭证的 PowerShell 会话，不涉及其他 Owner 或独立的 TypeScript 客户端 |

用 `cu acquire -Context notes -LeaseSeconds 3600` 创建有效期一小时的会话。时长仅在申请时设置，范围 1～86400 秒，默认 900 秒。成功的会话操作和 `cu heartbeat -Context notes` 按该时长续期。`heartbeat` 返回 `leaseSeconds` 和到期时间 `expires`（Unix 毫秒）。状态、会话列表和历史查询不续期。

`cu status` 的 `running` 表示 Manager 是否在线。`state=standby` 时管理接口可用，`backend.state` 说明 TC 是否正在启停。无目标的 `acquire` 只需 Manager。`windows`、带目标的 `acquire`、`target`、`start`、`doctor -Live` 和经确认的应用启动会按需唤醒 TC。同一轮唤醒共用一次启动结果。后台意外退出会清除原窗口绑定和操作引用，需用 `cu target` 重新选择目标。请先核实上一条输入的结果。

在 `config/user.local.json` 中用 `idleSeconds` 设置空闲时间（默认 60 秒），用 `idleAction` 选择策略。有窗口绑定或在途操作时保持运行。

| `idleAction` | 空闲到期行为 |
|---|---|
| `auto`（默认）、`exit` | 未固定且没有会话时退出。已固定或还有未绑定的会话时释放 TC，保留 Manager |
| `standby` | 始终保留 Manager，释放空闲 TC |
| `keepAlive` | 保留 Manager 和已经启动的 TC |

`cu start` 固定本次 Manager，空闲时仍可释放 TC。待机保留未绑定会话及各自的到期时间。Manager 重启后旧凭证失效。

配置项 `startupSeconds` 默认为 14 秒，可设为 2～120 的整数。取得启动互斥锁后，PowerShell 就绪检查、Node 启动、后端连接和能力检查共用一个截止时间。等待互斥锁另计，普通请求与单次 RPC 的超时仍由 `requestSeconds` 和 `rpcSeconds` 控制。

## 窗口选择与管理

`cu windows` 显示精简列表，`*` 标记有焦点的窗口。应用名、去掉 `.exe` 的应用名或完整标题均可匹配。遇到多个匹配时，先核对实际窗口，再从下面的申请方式中选一种。`-WindowId` 使用 TCM 返回的 ID。

```powershell
cu windows -Full
cu acquire -WindowId '<window-id>'
cu acquire -Pid 12345
cu acquire -Title '计算器'
cu acquire Notepad -Wait -Timeout 10
```

`-Wait` 在查无目标时等待，不会消除歧义。也可以先 `cu acquire`，再 `cu target Notepad`。重新绑定会丢弃本会话原有的树和截图坐标。

**排查状态**

```powershell
(cu info -Diagnostic).diagnostic | ConvertTo-Json -Depth 6
```

普通 `info` 保持原有输出。加上 `-Diagnostic` 后，`native` 表示原生绑定是否通过复核，`sources` 说明各字段取值来源，`differences` 只列出能比较且不同的字段。两次取样有时间差，边框定义也可能不同。诊断复用本次读取，不持续轮询。TypeScript 和批次可在 `info` 步骤传 `diagnostic: true`。

| 字段 | 取值规则 |
|---|---|
| 身份、标题、`bounds`、显示器和层级 | 采用 TC，截图和输入坐标始终沿用 TC 窗口边界 |
| `focused`、`state` | `verified` 时采用 Win32，否则沿用 TC |
| `onScreen` | `verified` 时双方均可见才为真，否则沿用 TC |
| `pointerInside` | 由 Win32 提供，绑定缺失（`unavailable`）或未通过复核（`unverified`）时为 `null` |

窗口管理会改变桌面，按需单独执行。移动和调整大小前先还原到普通状态。位置和尺寸使用 Windows 窗口外框物理像素，可能与截图边界不同。

```powershell
cu focus -Foreground
cu restore -Foreground
cu resize 1000 700 -Foreground
cu move-window 100 100 -Foreground
cu maximize -Foreground
cu minimize -Foreground
```

`cu launch $exe -Foreground -ConfirmAction` 需要本地可执行文件的绝对路径，启动后再绑定。`cu close -Foreground -ConfirmAction` 请求关闭当前窗口，先检查未保存的工作。窗口消失不代表进程退出。`WINDOW_STATE_TIMEOUT` 表示已发出请求，但尚未确认结果。

## 截图与坐标

```powershell
$pic = cu shot
$pic.frame.id
$pic.bytes
$saved = cu shot -Save
$saved.path
cu shot -Format png -Save ./captures/
cu shot -Region 100,100,600,400 -MaxDimension 480 -Save ./area.jpg
```

| PowerShell 调用 | 返回的截图字段 |
|---|---|
| `cu shot` 或 `cu shot -Base64` | `frame`、`format`、`bytes`、`image` |
| `cu shot -Save` 或 `cu shot -Save <路径>` | `frame`、`format`、`bytes`、`path` |
| 同时指定 `-Save` 和 `-Base64` | 另含 `image` |

普通 PowerShell 显示隐藏 `image`，用 `$pic.image` 可读取完整 Base64。`-Json` 会序列化全部返回字段。避免把含图片的 JSON 写入日志。操作附带的 `-Shot` 使用相同规则，截图位于返回值的 `snapshot` 中。

- 单独传 `-Save` 时，读取生效配置中的 `screenshotDir`。相对路径以项目根目录为基准，默认示例为 `./screenshots/2026-12-13/22-26-57-123.jpg`。也可设为绝对路径。配置在下次调用时读取。
- 命令行路径相对于当前 PowerShell 目录，也支持绝对路径。已有目录或以 `/`、`\` 结尾的路径表示目录，缺失时自动创建，直接在该目录内命名。其余路径表示文件，父目录须存在，拒绝覆盖。批次含多张截图时请用默认目录或指定目录。
- 自动命名采用本地时间 `HH-mm-ss-fff`，重名追加序号。扩展名按实际格式选择 `.jpg`、`.png` 或 `.webp`。默认目录已加入 `.gitignore`，保存的截图不受日志轮转影响。
- `-Region` 依次为窗口内的 X、Y、宽度、高度。`-Cursor` 请求包含鼠标指针。
- `-Format` 可选 `jpeg`、`png`、`webp`，以实际后端支持为准。文件扩展名不决定编码格式。`-Quality` 为 1～100；`-MaxDimension` 设置最大边长，0 表示不指定缩放上限。

| 鼠标输入的 `-Space` | 坐标含义 |
|---|---|
| `window` | 默认，相对于目标窗口 |
| `screen` | 屏幕坐标，转换后须位于目标窗口内 |
| `normalized` | 0～1，`0.5 0.5` 表示窗口中心 |
| `screenshot` | 指定截图中的像素坐标，需提供 `-Frame` |

截图坐标按裁剪和缩放自动换算。先查看 `$pic.path` 指向的图片，再决定点击位置。

```powershell
$pic = cu shot -Region 100,100,600,400 -MaxDimension 480 -Save
$pic.path
```

例如，确认目标位于图片像素 `(120, 80)` 后可用 `cu click 120 80 -Space screenshot -Frame $pic.frame.id`。只接受当前会话最近的有效 Frame，时限 30 秒。输入、换绑或窗口几何变化后需重新截图。画面自行变化时也应重新确认。

## 输入与等待

默认后台输入要求目标可见且未最小化。应用可能忽略输入，TCM 不自动切到前台。以下示例会点击、输入、撤销或拖动，请只在专用空白窗口中按需执行，先核对坐标和插入点。

```powershell
cu click 0.5 0.5 -Space normalized
cu type 'Hello from TCM'
cu key Enter
cu hotkey Ctrl Z
cu scroll 300 200 -3
cu drag 100 100 300 200 -Duration 500
```

`right`、`middle`、`double` 分别执行右键、中键、双击。点击和按键可带 `-Ctrl`、`-Alt`、`-Shift`。`scroll` 参数为 `x y dy [dx]`，按行滚动，每个方向为 -100～100。前台输入需要焦点。`move` 和 `hold` 仅支持前台，`down/up`、`keydown/keyup` 必须在同一前台批次配对。

`drag -Duration` 接受 1～3000 毫秒，默认 300。TCM 将请求时长转换为秒数字符串，实际耗时由 TC 决定。Windows 上实测 TC 0.19.1 相同距离的前台拖拽请求 100、1000 和 3000 毫秒，均约半秒完成。

TC 启动后可查 `(cu status -Full).compatibility.inputPairs`。本机实测 TC 0.19.1 明确不支持单独按下和松开，值为 `false`。TCM 在执行前拒绝 `hold`、`keydown/keyup`、`down/up`，返回 `UNSUPPORTED`、`feature=inputPairs` 和 `dispatched=false`。批次中有这类步骤时，整批不执行。可按需要选用 `key`、`hotkey`、`click` 或 `drag`。`null` 表示尚无明确声明。

下面前五条只等待，最后两条满足条件后会点击一次。

```powershell
cu wait-window -Timeout 10
cu wait-focus -Timeout 5
cu wait-pointer-inside -Timeout 5
cu wait-change -Interval 300 -Timeout 10
cu wait-stable -Interval 300 -Samples 3 -Timeout 10
cu click 300 200 -WaitForPointerInside -WaitTimeout 5
cu click 300 200 -Foreground -WaitForFocus -WaitForPointerInside -WaitTimeout 8
```

- `-WaitForFocus` 等目标成为前台窗口。`-WaitForPointerInside` 等真实鼠标落在目标窗口未被遮挡的客户区，标题栏、边框和被其他窗口挡住的位置不算。它不要求鼠标移到点击坐标。`cu info` 的 `pointerInside` 为 `null` 表示无法判断。
- 等待本身不抢焦点、不移动鼠标，也不切换投递方式。前台输入只要启用上述任一等待，就同时要求焦点。没加等待参数的前台输入仍会在失焦时直接报错。
- 条件已经满足时直接执行。否则默认每 200 ms 检查一次，条件恢复并持续满足 200 ms 后复核目标和坐标，再发送原指令一次。需要先看页面有没有变时，用独立等待命令，重新截图后再决定是否点击。
- `-WaitTimeout` 按秒，默认 10，两个条件共用一个期限；`-Interval` 为 100～5000 ms。默认值分别见 `waitSeconds`、`waitPollMs`、`waitStableMs`。独立等待也可直接用 `-Timeout`。任何等待都不能超过整个请求剩余时间。
- `maxWaitSeconds` 是服务端等待上限（默认 300 秒，可设为 1～300 的整数）。例如 `cu wait-focus -Timeout 9999` 或输入时指定 `-WaitTimeout 9999`，会立即返回 `WAIT_LIMIT_EXCEEDED`，不会等待或发送输入。显式指定的值都必须在上限内，合法时以较短期限为准。修改配置后需在服务空闲时重启，运行中的上限看 `cu status`。
- 输入等待期间窗口移位、缩放或最小化会取消操作。超时返回 `WAIT_TIMEOUT`，其中 `unmet` 说明未满足的条件，`dispatched: false` 表示本步未发送；稍后恢复也不会补发。已按住键或鼠标按钮时不能插入这类等待。

`-Timeout`、`-WaitTimeout` 以秒计，`cu wait 500`、`-Delay`、`-Duration`、`-Interval` 以毫秒计。`wait-change` 和 `wait-stable` 比较截图字节，可用 `-Region` 排除动画区域。附加 `-Shot -Delay 500 -Save` 可在操作后等半秒并保存截图。更多见[控件定位](accessibility.md)和[结果管理](results.md)。
