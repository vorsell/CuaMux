# CuaMux 本机协议样例 / Local protocol examples

[中文](#中文) · [English](#english)

## 中文

调整已有分组授权时，面板在 `selection` 上设置 `adjust: true`，保留的组只传 `id` 和 `keep: true`，不得替换作用域或延长时限。后台在提交时检查授权和权限组版本。参见[权限说明](../../Docs/Cn/Permissions.md)。

本目录中的 JSON 使用虚构标识。它们是[离线测试](../../Tests/CuaMux.ProtocolTests/ContractCases.cs)的输入，适合其他语言核对消息格式。离线示例使用模拟执行端。Windows 普通执行端可显式启用，使用同一登录会话的普通权限进程。

| 交互 | 样例 |
| --- | --- |
| 协商通道、版本、实例、代次、权限和能力 | [请求](Hello.json) · [成功](Welcome.json) · [主版本冲突](Conflict.json) |
| 客户端 | [建立身份](ClientOpen.json) · [提交命令](ClientCommand.json) · [多图批次](ClientBatch.json) · [携审批回执关窗](ClientApprovedClose.json) · [准备关闭后台](ClientStopPlan.json) · [预留的控件点击格式](ClientClick.json) |
| 内部批次与逐步结果 | [点击后等待](Execute.json) · [点击已投递，等待已取消](Result.json) |
| 急停来源 | [客户端申请急停](ClientEmergency.json) · [Broker 实体停止信号](StopSignal.json)（仅专用管道，不能作为 RPC 提交） |
| 独立控制通道 | [取消指定请求](Cancel.json) · [停止](Stop.json) · [停止确认](Stopped.json) |

### 客户端离线示例

在 Windows 的 PowerShell 7 中从仓库根目录运行。先构建 Release 解决方案。使用独立终端，避免覆盖其他模块的同名命令。

```powershell
Import-Module ./Scripts/Cu.psm1
cu status
$status = cu start
if (!$status.simulated) { throw 'This example requires the mock executor' }
try {
    $s = cu acquire Editor -Context demo -LeaseSeconds 120
    cu tree -Context demo
    cu click -Context demo
    cu release -Context demo -Session $s.session
} finally {
    cu stop
}
```

- `status` 和 `doctor` 离线时不启动服务。`start` 固定管理进程，首次枚举或绑定时唤醒模拟端。真实 Driver 尚未加载。`shot` 返回合成字节，默认隐藏 Base64。
- 每条客户端连接依次发送 `hello`、`client.open`、一次 `client.command`。客户端握手不指定执行端代次。服务端通过实际管道对端核对进程。无凭证的 `inspectOnly` 连接只能读状态或诊断。
- 首次打开返回的随机凭证只通过私有输入输出传递。模块按 Owner 在内存保管，跨进程继续需要同一 Owner、Context 和仍有效的 `-Identity`。不要打印、记录或提交凭证。重启后旧凭证失效。
- 同步请求在连接中断时请求取消。显式 `-Queue` 返回任务 ID，通过 `cu task -Id $id` 在同一上下文查询。添加 `-Cancel` 可取消等待或阻止后续步骤，已经发出的输入无法撤回。停止时用 `cu emergency` 返回的 `epoch` 显式恢复，旧任务不会重放。

### 面板与托盘

在普通权限的 PowerShell 7 加载模块后使用。直接启动面板程序不会连接到 Manager。

```powershell
cu start -Gui tray      # off、tray、window，默认 off
cu gui status
cu gui show
cu gui requests         # 可加 -Id 指向可见申请
cu gui hide             # 收回托盘
cu gui restart          # 仅重启面板
cu gui exit             # 仅退出面板
```

双击托盘图标打开面板。Alt+1 至 Alt+4 依次切换会话、权限、运行管理和设置，Esc 或关闭按钮收回托盘。权限页可缩小申请范围、委派和收回权限。代理启动仍由用户处理 Windows UAC。运行管理中的关闭计划作用于本实例。暂停后的积压输入默认不会执行。

“运行管理”底部按“面板”和“后台”分组。“重启面板”保留会话、待审申请、界面偏好和定时计划。“重启后台”需要在面板确认，随后结束会话、清空队列与申请、撤销授权和定时计划。新进程按配置启动并重新打开运行管理页。急停期间禁止重启后台。若旧 PowerShell 会话收到 `STALE_CREDENTIAL`，用 `cu start -Reset` 重新连接并按需申请权限。

“运行管理”中，秒数填 0 时点击关闭会要求确认。正数可设倒计时或连续空闲计划。重启始终单独确认，忽略输入的秒数。

“设置”按组编辑[默认配置](../../Config/Manager.example.json)的用户覆盖。每一项显示本次运行值，悬停可查看保存值和默认值。“应用设置”仅调整本次后台，跳过需重启项。“保存”写入用户文件，供下次启动读取。两者可以先后使用。组重置先填回默认值，保存后移除该组的覆盖。“重新读取”丢弃草稿。急停键可手输或点键盘图标录制，Esc 或失焦取消。录制只改草稿，原组合仍可触发急停。点击“应用设置”后才切换。顶栏始终显示本次配置和监听状态，模拟环境不接管键盘。

在 `Config/Manager.local.json` 可设置以下字段。主题可选 `system`、`light`、`dark`，`gui.language` 填写[面板语言包](../../Docs/Languages.md)代码。随附 `zh`、`en`，可添加其他语言。界面的临时选择由 Manager 持有至本实例结束。

```json
{
  "gui": { "startup": "off", "language": "zh", "theme": "system", "restartLimit": 2, "allowShow": true },
  "sounds": { "enabled": true, "emergencyStop": true, "resume": true, "warning": true, "respectQuiet": true },
  "approvalNotification": { "windows": true, "sound": true, "intervalSeconds": 10, "reviewerDelaySeconds": 5,
    "repeatSeconds": 0, "notifyWhenFocused": false, "autoShow": false, "autoFocus": false }
}
```

托盘底色分别表示待机（灰）、空闲（蓝）、已连接或执行中（绿）、全局暂停（黄）、紧急停止（红）。右下角优先显示异常，其次是待审和管理员代理。悬停查看同时存在的状态。

四种提示音使用软槌马林巴。`sounds.enabled` 控制自动提示音。在“通知与声音”点四个播放按钮可单独试听，试听不修改设置、不触发操作，也不受自动提示开关或勿扰设置影响。真实急停和恢复音优先。待审音沿用 `approvalNotification.sound`，与横幅共用汇总计时。其余三项分别在进入急停、成功解除急停、出现新的异常时响起。普通暂停与继续不响。默认 `respectQuiet` 参考 Windows 返回的通知可用状态，无法保证与勿扰规则完全一致。关闭声音不影响停止与审批。

关闭常驻面板后，声音由 Manager 宿主直接播放。启用 Windows 横幅时仍可临时启动通知进程，横幅自身静音。通知只给出数量，点击后仍须在面板处理。勿扰模式下可双击托盘图标进入待审页。默认允许客户端唤回界面。隐藏、重启和退出需要运行管理权。对话获授 `Gui` 后可使用 `cu gui view` 查看权限范围内的内容，管理命令始终校验原身份。客户端不能直接操作受信任的审批界面。

### 普通执行端

首次使用请按 [Windows Driver 下载与校验](../../Docs/Driver.md#中文) 配置 DLL，用 `cu wake` 验证加载结果。

Windows x64 支持按需启动独立执行端。只在需要访问真实桌面时，为本机 `Config/Manager.local.json` 设置 `desktop.library`，值为经过校验的 Driver 0.76.8 Windows x64 版 `cua_driver_sdk.dll` 的绝对路径。未配置时使用模拟端。路径变化需要重新启动 Manager，真实端加载失败会报告错误。请先确认没有其他会话在用同一实例。

以下操作只枚举和读取。`windows` 的 `id` 是临时标识。选择目标时核对标题、PID 和权限，避免用模糊标题直接投递输入。

```powershell
Import-Module ./Scripts/Cu.psm1
cu windows
cu status
```

- `cu acquire <id> -ProbeMode async` 绑定目标。可选 `sync`、`off`。`cu info` 更新窗口信息，`cu tree` 重新采集，`cu snapshot -Id <id>` 只读历史。用 `cu find -Role Button -Search <pattern> -Regex` 搜索，`cu snapshots` 列出历史，`cu diff -Against <older-id>` 对比当前快照。使用 `-Offset`、`-Count` 续读。
- `cu shot` 返回内存数据和 `frame.id`，`-Region x,y,w,h` 先裁剪，`-MaxDimension 640` 再等比缩小。`-Save` 写入 `Screenshots/`（可用 `screenshotsDirectory` 更改）。日志独立放在 `Logs/` 的实例子目录中。两项均支持基于项目根目录的相对路径或绝对路径。截图也可指定完整文件路径。已有文件不会被覆盖。
- 点击必须提供同一次采集的 `-Snapshot` 和 `-Element`，或当前会话的 `-Frame` 及局部像素 `-X`、`-Y`。参见[客户端坐标请求](ClientFrame.json)和[内部控件步骤](DesktopStep.json)。控件令牌和 HWND 只留在执行进程中。刷新树或写入会取消旧控件引用的操作资格。
- `press`、`type`、`setValue`、`drag`、`scroll` 默认按后台能力处理。只有显式指定 `-Foreground` 的受支持动作才可在目标已获得焦点时发送前台输入。后台失败不会自动切换。`activate`、`moveWindow`、`resize`、`minimize`、`maximize`、`restore` 和 `close` 可能改变实际窗口状态。`close` 只发出正常关闭请求。
- `dispatch=sent` 表示已投递。不能仅据此推断效果。急停可以阻止后续步骤，已投递的拖拽仍可能完成。`cu release` 结束当前绑定。

#### 0.5.1 命令映射

- `Invoke-CuaMux` 可避开其他模块的 `cu` 别名。`cu identity -ExportTo <新文件>` 显式导出已绑定身份，下一 PowerShell 进程可用 `cu info -IdentityFile <文件>` 续接。文件用当前 Windows 用户的 DPAPI 保护，含敏感身份凭证，仅限自己保管。客户端核对后台实例、Context 和原会话，禁止按名称自行接管。
- `waitWindow` 接受 `-WindowId`、`-Title` 精确匹配和 `-ProcessId`。`waitFocus`、`waitPointerInside`、`waitChange`、`waitStable` 映射为 `run` 步骤。前台输入自动等焦点，`-WaitForFocus`、`-WaitForPointerInside` 可以组合使用。`-IntervalMs`、`-TimeoutMs` 均为毫秒。画面支持 `-Region x,y,w,h`，稳定次数用 `-Samples`。PowerShell 单条及批次用 `moveWindow`，协议中的 `move` 仍只移动窗口。
- `find -AutomationId FixtureEdit -Actions set_value,text` 精确匹配控件标识，要求动作列表包含全部指定项。可组合 `-ExactName`、`-ExactValue`、`-Role`、`-Interactive $true`、`-States enabled,focused`。动作列表是应用报告的能力，只读框和禁用按钮仍可能有动作。
- `find -Search` 默认搜索名称和值。加 `-Field name|value|automationId|actions` 限定字段，如 `cu find -Field actions -Search '^tog' -Regex`。逐项搜索动作，`-CaseSensitive` 控制大小写。`element -Snapshot <id> -Element <id>` 返回详情和祖先 ID，附 `-Field name` 或 `-Field value` 后按 `nextOffset` 续读。`truncated` 标识本地保留上限，`upstreamTruncated` 来自上游。
- `history -Id <taskId>` 查看当前身份及 Context 的步骤回执，`lastCompleted` 从 0 计。`next=verifyTarget` 时先检查实际效果。历史有界且不包含输入正文，详细任务结果仍受授权期限限制。

#### 0.5.1 P1 常用操作

- `cu help` 和 `cu version` 只查询本机。`cu owner` 显示身份来源和摘要，绑定后列出权限范围内的持有人。`cu doctor` 为被动查询。持有运行管理权时，`cu doctor -Live` 可唤醒执行端并核对窗口目录，`cu config` 显示有效值与来源，隐藏路径。`source` 比较默认、已保存与运行值，显式填写默认值和省略该项等效。
- `cu reserve` 预留当前 Context，`cu bind -Session <id> -WindowId <id>` 保留编号。`cu rebind -Session <id> -WindowId <新窗口> -ConfirmAction` 要求没有在途及排队任务，成功后使用新会话编号。关闭可用 `cu close -WindowId <id> -ProcessId <pid>` 双重核对。省略时仍核对绑定的原生窗口及进程身份。
- `cu launch editor -ConfirmAction` 仅限已启动的普通后台、真实执行端和运行管理权。由本机操作人将固定程序登记在 `Config/Applications.local.json`，例如 `{"editor":{"file":"D:/Apps/Editor.exe","arguments":[]}}`。命令只交别名，可附 `-Title` 和 `-TimeoutMs`。只等待新进程自己的普通窗口，不自动绑定。若返回 `started=true`，先核对实际窗口，避免重复启动。
- `cu shot -Preset small -Format jpeg -Quality 85 -Cursor -Save -PassThru` 同时保存并返回图像。预设 small、medium、large 的最大边为 640、1280、1920，和 `-MaxDimension` 二选一。默认 PNG，最大边 8192，单附件上限 4 MiB。`-AfterShot` 在同一批次末尾增加截图，消耗一步。保存仅限同步，路径后缀须匹配。附图或写盘失败时，应先查 `history`，不能据此重发输入。
- `-Space screenshot` 使用返回图的像素，必须传有效的 `-Frame`。默认宽松模式下，`window`（外框）、`client`（客户区）、`screen`（虚拟屏幕）和 `normalized`（外框首末像素对应 0 和 1）可独立使用。严格模式要求所有坐标带帧，自定义模式可分别配置。显式传入的帧始终会校验。用 `snapshot`、`find`、`element` 配合 `-Frame` 可查看控件与截图相交的矩形。
- 截图先获取原始分辨率，`-Region` 在原图内裁剪，再用 `-MaxDimension` 缩小。之前受 Driver 默认缩放影响的大窗口需要重新核对裁剪区域。`frame.imageBounds` 表示原图在窗口内的位置，缺省表示整窗，宽度为 0 表示无法可靠定位。`frameToWindow` 已合并边框与裁剪偏移。横向按 `offsetX + floor((x + 0.5) * scaleX)` 换算到窗口物理像素，纵向同理。精确比例为 `frame.source.width / frame.width` 和 `frame.source.height / frame.height`。按图点击请直接传返回图坐标，无需预先换算。
- `frameActionable` 只表示回执生成时的资格。为 `false` 时查看 `frameActionableReason`。未知边界（`UNMAPPED_IMAGE_BOUNDS`）不提供映射。采集发生冲突（`FRAME_INVALIDATED_DURING_CAPTURE`）、随后失效（`FRAME_INVALIDATED`）、被替换（`FRAME_REPLACED`）、过期（`FRAME_EXPIRED`）或额度耗尽（`GRANT_EXHAUSTED`）时仍可查看图片。多图逐项查 `captures[].actionable`、`actionableReason` 和 `frameToWindow`，顶层对应最后一张。
- 审计通过 `Reference` 和 `Step` 关联派发与回执。`Delivery` 是请求的投递模式，`Space` 是坐标系，`Effect` 是执行端提供的效果验证结果。后台投递也可发给当前前台窗口。`Sent` 只确认投递，`Unverified` 需要再观察应用。审计不保存原始指令、输入文本、按键或具体坐标。
- 指针等待要求鼠标位于未被遮挡的窗口客户区。等待输入期间观测到窗口位置、大小、DPI 或状态变化时，该步会被拒绝，重新核对窗口后再决定是否操作。
- `find -Node` 的搜索范围包含该节点本身。要观察新状态，请先采集 `tree`，再用返回的快照 ID 查询。比较缓存时，`geometryOnly=true` 表示唯一配对的节点只有位置或尺寸发生变化。在已配对的父控件下优先按角色和唯一 `automationId` 配对，再用角色和名称，最后参考窗口内矩形及相邻控件。重复候选和不完整采集中的增删保留 `ambiguous`。
- `diff` 的 `changed` 项包含 `matchedBy` 和 `fields`，如 `fields.name.before` 与 `fields.name.after`。长文本仅预览前 256 个 UTF-16 代码单元并标记 `clipped`，按两端的节点 ID 用 `element` 续查。差异和 `automationId` 只能帮助定位，投递仍需有效的快照和节点 ID。
- `cu movePointer -Foreground -Frame <id> -X 20 -Y 40` 会移动真实指针，须目标在前台且落点未被遮挡。`doubleClick` 单次投递，支持前后台左键。修饰键仅开放 `click -Foreground -Modifiers ctrl` 的坐标左键。其他组合返回 `UNSUPPORTED`。写操作后重新取图。
- `dropSnapshot -Id <id>`、`clearSnapshots` 默认保护最新快照，显式 `-IncludeCurrent` 才能删除。`desktop.snapshotIdleSeconds` 默认 300 秒，仅回收旧快照，0 关闭过期。`diff -Summary` 只取统计，`diff -Paths` 含比较路径。`results`、`dropResult -Id <id>`、`clearResults` 管理当前身份和 Context 的分页结果。`-Full` 展开本次显示，`-Paged` 保存可分页结果。`result -Id <id> -Page 2 -Offset 0 -Count 80` 只读取第二页的一段，不重新执行任务。
- `tasks` 列出排队和执行中的任务。`pause -Pending hold|reject|cancel` 分别保留排队、拒绝新增、取消现有积压。`-InFlight step|finish|cancel` 分别在当前步后停、让当前批次完成、请求取消。默认 `hold` 和 `step`。恢复积压输入仍需 `resume -IncludeInput`。急停、过期和撤权始终优先。
- `standby` 只回收执行端。`stop -WhenNoSessions` 等最后的会话或预留释放，配合 `-IdleSeconds 60` 要求连续一分钟无会话。`stop -Cancel` 撤销计划。`restart -Epoch <当前代次> -ConfirmAction` 重启整个后台，新实例不继承身份、会话、任务或授权。重连时使用 `start -Reset`。

### 消息与分帧

- 采用 JSON-RPC 2.0 的请求与响应格式。每条请求包含字符串 ID 和对象参数，响应返回相同 ID。原型不接受通知和 JSON-RPC 数组批次。一次执行的多步操作放在 `steps` 中。
- 连接建立方限定允许的方法。客户端独立连接。Manager 只在与所启动面板进程绑定的专用管道上接收[面板动作](PanelAction.json)。内部业务通道使用 `execute`，控制通道使用 `control`，两条管道分别用 `hello` 握手。主版本不同则拒绝，次版本取较低值。
- 帧头为 4 字节无符号大端长度，随后 1 字节类型和内容。长度包含类型，排除长度字段本身。类型 1 是 UTF-8 JSON，最多 256 KiB。类型 2 是二进制块。
- 单个结果最多携带一个 4 MiB 以内的附件。结果中的 `attachment` 给出 `attachmentId`、`mediaType` 和 `byteLength`。其后连续发送 64 KiB 的块，末块按剩余长度发送。整份附件发完后才允许下一条消息。控制通道独立收发。
- 同一执行端代次内，业务 ID 是按发送顺序递增的正十进制整数字符串。响应可乱序返回。按实例、代次、请求 ID 和 `stopEpoch` 关联。每连接最多 8 个在途请求，每批最多 32 步。
- `remainingMs` 是剩余预算，`expiresAtMs` 使用同机开机后的单调毫秒计数。两者取较早期限，样例中的时间仅供解析。接受取消或停止后不会自动重发输入。客户端恢复需要显式操作。
- `dispatch` 描述投递状态。效果需要证据，普通点击可省略 `effect`。失联后无法确认写操作时保留 `unknown`。停止确认不承诺撤回已发出的输入。

### 管理员代理

仅在受信任的 Windows 开发目录中使用同一份 Release 构建。从普通 PowerShell 启动。实机须显式配置本机 Driver。可选 `cu start -Elevated` 经用户 UAC 预启动 Broker，普通 Manager 保持原权限。代理在线不授予窗口操作权。

1. 用 `cu windows` 核对目标。用 `cu acquire <id> -Elevated -ProbeMode off` 登记待授权窗口。
2. `cu request -Kind elevation` 默认申请只读 300 秒、10 次。需要激活时单独申请 `-Abilities read,activate`。普通目标遇到高权限或权限未知的前台时也需要目标窗口的激活授权。
3. 根据返回的 `next` 操作。默认 `dialog` 等待用户审核，用 `cu gui requests -Id <id>` 定位申请。显式配置 `requests.elevation` 为 `twoStep` 时，收到 `askUserThenConfirm` 后先向用户说明范围，获得同意后再由原调用方执行 `cu confirm -Id <id> -Version <version>`。该操作仅代表调用方确认。Windows UAC 由用户处理。
4. 使用 `cu requests` 核实授权，`cu notifications` 查看提示，`cu revoke -Id <id>` 单独撤权，`cu brokerStop` 停止代理。内部[授权消息](Authorize.json)不接受客户端直接提交。

### 紧急停止

真实 Windows 执行端可在 `Config/Manager.local.json` 中加入以下片段，保留已有的 `desktop` 配置。默认不开启监听。切换键位、拦截、跟随提权、启用监听和手动恢复策略均可在运行中应用。文件改动由有运行管理权的调用方执行 `cu reload`。切换时请松开组合键。已有步骤执行中会报告忙，等当前操作结束后再试。切换期间暂停新投递，冲突时恢复旧配置，恢复失败则进入急停。无需为换键启动管理员代理。

```json
{
  "emergencyStop": {
    "enabled": true,
    "hotkey": "Ctrl+F10",
    "consume": true,
    "followElevation": true,
    "requireManualResume": true
  },
  "stopPolicy": "retain"
}
```

- `(cu status).emergencyStop` 显示来源、安装状态、交接和当前前台覆盖估计。等待 `hookReady`，检查 `coverage`。遇到权限未知、覆盖不足或安全桌面时，不能依赖热键。启用跟随提权后，已获准的 Broker 可接管监听，无需为热键单独请求 UAC。
- `consume` 只拦截匹配的实体触发键。设为 false 时前台程序也会收到它。系统标记为注入的事件不触发停止。切换后松开组合键再按。
- 有急停权的客户端可用 `cu emergency`。检查 `(cu status).stop` 和 `(cu status).execution`，确认现场与释放结果后，有恢复权的客户端可用 `cu resume -Epoch (cu status).epoch` 解除客户端发起的停止。实体键和面板发起的急停默认由用户在面板点击“解除急停”并确认。关闭手动恢复时，仅在至少 1 秒、已确认停止、清理完成且没有不确定结果后才自动恢复。
- 停止丢弃旧任务。已投递输入仍可能送达。默认保留有效授权并继续计时，`revoke` 撤销管理员授权，`shutdownBroker` 还会关闭代理。

## English

The JSON files use synthetic identifiers. They are fixtures for the [offline tests](../../Tests/CuaMux.ProtocolTests/ContractCases.cs). The local Windows CLI connects to a standard-user Manager and a mock executor. Build the Release solution, then import [Cu.psm1](../../Scripts/Cu.psm1) from PowerShell 7. The [example above](#客户端离线示例) uses synthetic targets only.

- The client sends a client hello, [client.open](ClientOpen.json), then one [client.command](ClientCommand.json) per connection. Transport identity and an opaque credential determine access. Never log credentials or rely on a display name. Reconnect with the same owner, context and credential while the Manager instance and lease are still valid.
- Offline status checks do not launch a server. The first window query or acquisition starts the mock executor. Explicitly queued commands survive client disconnects. Use `cu task -Id $id -Cancel` in the same context to cancel remaining steps. Previously sent input cannot be undone. An emergency stop blocks dispatch until an authorized resume with the current stop epoch.

- [Hello](Hello.json), [welcome](Welcome.json) and [version conflict](Conflict.json) illustrate negotiation. Each pipe starts with its own handshake. A major mismatch fails. Peers negotiate the lower minor version.
- Client commands include [a multi-image batch](ClientBatch.json), [resubmission after approval](ClientApprovedClose.json) and [a shutdown plan](ClientStopPlan.json). Replace the example ticket with the ID for the same approved operation.
- [Client click](ClientClick.json) is a draft client contract. The [execution request](Execute.json) and [per-step result](Result.json) are internal. A separate control pipe carries [cancel](Cancel.json), [stop](Stop.json) and [acknowledgement](Stopped.json).
- The JSON-RPC 2.0 profile uses string IDs and object parameters. It excludes notifications and RPC batch arrays. The authenticated channel determines allowed methods. Each execution carries up to 32 steps, with up to 8 requests in flight.
- A four-byte unsigned big-endian length counts the type byte and payload. Type 1 carries up to 256 KiB of UTF-8 JSON. Type 2 carries binary data. One optional attachment of up to 4 MiB follows its response in consecutive 64 KiB chunks, with a shorter last chunk if needed. Read exactly `byteLength` bytes before the next JSON frame.
- Execution IDs increase in send order as decimal strings. Correlate out-of-order replies by instance, generation, ID and stop epoch. Respect the earlier of the remaining budget and the machine-local monotonic deadline. The fixture deadline is illustrative.
- Dispatch and observed effect are separate. A click can be sent without evidence of its effect. Keep uncertain writes unknown after disconnect. Never replay them automatically. A stop acknowledgement cannot retract previously delivered input.

### Panel and tray

Use `cu start -Gui window` to open the panel, `tray` for a tray icon, or `off` (default) for on-demand use. Use `cu gui status`, `cu gui show` or `cu gui requests -Id <id>` on a running instance. Double-click the icon to open it. Alt+1 through Alt+4 select a page. Esc and the close button hide the window. Runtime managers can use `cu gui hide`, `cu gui restart` and `cu gui exit` without ending the Manager. Change language and theme in the sidebar. The [sample settings](#面板与托盘) apply at startup. Set `gui.language` to a [language pack code](../../Docs/Languages.md#english). The bundled codes are `zh` and `en`.

The tray shows standby (gray), idle (blue), connected or executing (green), paused (amber), or emergency stop (red). Warnings take precedence over pending reviews and the broker badge. Hover to see concurrent states.

In **Runtime**, **Restart panel** keeps sessions, requests, preferences and timers. **Restart Manager** requires confirmation and is unavailable during an emergency stop. It ends sessions, drops queued work, requests and timers, and revokes access. The new process loads its configuration and reopens Runtime. If an existing PowerShell client reports `STALE_CREDENTIAL`, reconnect with `cu start -Reset` and request any necessary permissions again.

The Manager host plays four marimba cues even when the panel is closed. Set `sounds.enabled` to `false` to mute automatic cues. The four play buttons in **Notifications and sounds** preview clips without firing events or changing settings. Explicit previews ignore the automatic sound and quiet preferences. A real stop or recovery cue takes priority. Use `approvalNotification.sound` for pending reviews and `sounds.emergencyStop`, `sounds.resume`, or `sounds.warning` for the other cues. Ordinary pause and resume are silent. The default `sounds.respectQuiet` uses the Windows shell notification state, which may differ from Do Not Disturb policy.

A pending review can start a temporary notification process even with startup set to `off`. The review cue and silent Windows banner share a 10-second minimum interval by default. Opening a notification only displays current requests. If Windows silences the banner, double-click the tray icon to see pending reviews. Only the dedicated panel connection accepts [user decisions](PanelAction.json). When editing a grouped grant, the panel sends `adjust: true` in `selection`. Each retained group supplies only `id` and `keep: true` to preserve its scope and deadline. The Manager checks the grant and group revisions on submission. See [permissions](../../Docs/En/Permissions.md). Clients with `Gui` permission can read a scoped `cu gui view`. Each command still runs under its original identity.

In **Runtime**, enter 0 to request immediate shutdown with confirmation. A positive delay schedules a countdown or a period of continuous inactivity. Restart ignores the delay.

**Settings** shows each running value next to a brief explanation. **Apply** changes this run only and skips restart-only fields. **Save** writes overrides to `Config/Manager.local.json` for the next start. Use both to apply and keep a change. Reset edits one group. Saving then removes its overrides. Reload discards edits. See the [defaults](../../Config/Manager.example.json). Type a shortcut or select the keyboard icon to capture one. Esc or loss of focus cancels capture. Recording edits the draft only. The active shortcut remains in force until you select **Apply**. Check the header for the current shortcut and listener state. Simulation never installs a system listener.

Logs default to an instance folder under `Logs/`. Screenshots saved with `cu shot -Save` default to `Screenshots/`. Both directories accept absolute paths or paths relative to the installation root.

### Windows desktop executor

Follow the [Windows driver guide](../../Docs/Driver.md#english) to download and verify the DLL, then check the executor with `cu wake`.

The default installation uses synthetic windows. To opt into real desktop actions on Windows x64, set `desktop.library` in `Config/Manager.local.json` to the absolute path of the verified Driver 0.76.8 Windows x64 DLL, `cua_driver_sdk.dll`. Restart the Manager after changing the library. A failed native startup never silently selects the mock.

Run `cu windows`, check the PID and privilege, then use `cu acquire <id>`. The client receives opaque references. Use `cu tree` for a new tree, `cu find` for search, `cu snapshot -Id <id>` for cached reads and `cu diff -Against <id>` for comparisons. `cu shot` returns an in-memory image. `-Save` optionally takes a file path. Cropped coordinates refer to the returned image. See [frame clicks](ClientFrame.json) and [internal element operations](DesktopStep.json).

Background input never falls back to foreground automatically. Explicit foreground input requires focus. A sent action can have an unverified effect. Emergency stop blocks later steps, but an already submitted drag may finish. Release the binding with `cu release`.

In 0.5.1, use `Invoke-CuaMux` to avoid alias collisions. Explicit `identity -ExportTo <new-file>` and `info -IdentityFile <file>` resume the original binding. Protect the file as a credential. Its DPAPI protection is scoped to the Windows user. The client checks the instance, context and session.

`waitWindow` matches an exact title, window ID or PID. `waitFocus`, `waitPointerInside`, `waitChange` and `waitStable` are read-only steps. Use `-TimeoutMs` and `-IntervalMs` in milliseconds. Combine `-WaitForFocus` and `-WaitForPointerInside` before input. The PowerShell action `moveWindow` maps to wire action `move`. Filter `find` by exact name, value, role, interactivity and states. `cu find -AutomationId FixtureEdit -Actions set_value,text` requires an exact ID and all listed actions. Reported actions can include unavailable operations. By default `-Search` checks names and values. Limit it to one field with `-Field name|value|automationId|actions`, for example `cu find -Field actions -Search '^tog' -Regex`. Use `-CaseSensitive` for case-sensitive matches. Use `element -Field value` with `nextOffset` to read retained text. `history -Id <taskId>` returns scoped, zero-based receipts without target content. Verify unknown outcomes before any further input.

Cached `diff` matches siblings by role and unique automation ID, then by role and name. A unique window-relative rectangle plus an established neighbor can suggest a rename. Check `matchedBy` and `fields` on a changed row, such as `fields.name.before` and `fields.name.after`. Long text previews have a 256 UTF-16 unit limit and a `clipped` flag. Use the snapshot and node IDs with `element` for details. Ambiguous matches and additions or removals with incomplete coverage stay `ambiguous`. Always use current references for input.

#### 0.5.1 P1 commands

- `help` and `version` work locally. `owner` gives the identity source and digest. With runtime rights, `doctor -Live` may wake the executor and `config` shows effective settings with paths redacted.
- `reserve` and `bind -Session <id> -WindowId <id>` keep the reservation ID. `rebind` requires the original session, a new window ID, and `-ConfirmAction`. Use the new session ID. Pin a close with `-WindowId` and `-ProcessId`.
- Local operators can map an alias to a fixed executable in `Config/Applications.local.json`, for example `{"editor":{"file":"D:/Apps/Editor.exe","arguments":[]}}`. With runtime rights and a live driver, `launch editor -ConfirmAction` waits for a unique standard window in that new PID. Verify any unconfirmed start before retrying.
- `shot` defaults to PNG in memory. `-Preset small|medium|large` caps the long edge at 640, 1280 or 1920. JPEG quality defaults to 85. Use `-Cursor` for the current pointer or `-Save -PassThru` for both outputs. `-AfterShot` appends a capture to the batch. An image failure does not undo input.
- `-Space screenshot` requires a current `-Frame`. Loose mode also accepts `window`, `client`, `screen` and `normalized` without a frame. Strict mode requires one for all coordinates. Custom mode configures each space separately. An explicit frame is always checked. Pass `-Frame` to `find`, `element` or `snapshot` for clipped image bounds. Use `movePointer -Foreground` for the physical pointer, `doubleClick` for one native call and `click -Foreground -Modifiers ctrl` for a modified left click.
- Capture requests native pixels, then crops `-Region` before resizing. Recheck old regions on large windows previously scaled by Driver. `frame.imageBounds` locates the native bitmap inside the window. Omitted bounds mean the whole window. Zero width means an unknown origin. `frameToWindow` includes both the border and the crop. Compute window X as `offsetX + floor((x + 0.5) * scaleX)`, likewise for Y. Exact scales are `frame.source.width / frame.width` and `frame.source.height / frame.height`. For screenshot clicks, pass the displayed pixel directly.
- `frameActionable` applies at receipt time. When false, check `frameActionableReason`. Unknown bounds (`UNMAPPED_IMAGE_BOUNDS`) omit the mapping. Capture conflicts, invalidation, replacement, expiry and exhausted grants also block input. For batches inspect each entry in `captures` for `actionable`, `actionableReason` and `frameToWindow`. Top-level fields describe the last capture.
- Join audit events on `Reference` and `Step`. `Delivery` describes the requested input route independently of focus. `Space` records the coordinate system. `Effect` reports available verification. `Sent` alone cannot confirm an application response. Raw commands, typed text, keys and coordinates stay out of the audit.
- `dropSnapshot` and `clearSnapshots` protect the current tree unless `-IncludeCurrent` is set. Historical snapshots expire after 300 idle seconds by default. `diff -Summary` returns counts, `-Paths` includes paths. Manage paged output with `results`, `dropResult` and `clearResults`. `-Full` affects display only. `-Paged` stores the result, and `result` reads it without replay.
- `tasks` lists pending and running jobs. `pause -Pending hold|reject|cancel -InFlight step|finish|cancel` defaults to hold and step. Stop and authorization checks still apply. `stop -WhenNoSessions` supports an additional `-IdleSeconds` delay. `restart -Epoch <epoch> -ConfirmAction` checks runtime rights and starts a fresh instance. Reconnect with `start -Reset`.

### Elevated broker

Use a trusted, matching Release build in a standard PowerShell session with the local driver configured. Optional `cu start -Elevated` starts the Broker through Windows UAC and leaves the Manager at standard privilege. Each window needs its own grant.

Check `cu windows`, bind the selected target with `cu acquire <id> -Elevated -ProbeMode off`, then use `cu request -Kind elevation`. Defaults are read access for 300 seconds and 10 operations. Request activation separately with `-Abilities read,activate`. Follow the returned `next` field. The default `dialog` policy waits for a human decision. Use `cu gui requests -Id <id>` to show the request. For explicit `twoStep` testing, ask the user about the requested scope before responding to `askUserThenConfirm` with `cu confirm -Id <id> -Version <version>`. Caller confirmation is a workflow step. Windows still handles UAC.

Inspect `cu requests` and `cu notifications`. Use `cu revoke -Id <id>` for one grant or `cu brokerStop` to shut down the Broker. The internal [authorization message](Authorize.json) is restricted to the Manager and Broker.

### Emergency stop

For a live Windows backend, merge the [example settings](#紧急停止) into `Config/Manager.local.json`. A runtime manager can run `cu reload` to apply the file. In the panel, apply listener changes without restarting. Release the keys first. Wait for active operations to finish if the Manager is busy. Dispatch pauses during the switch. A conflict restores the previous setting. Failed recovery triggers an emergency stop. Listening is disabled by default. Check `(cu status).emergencyStop` for the source, hook readiness, handoff state and estimated coverage. Do not depend on the hotkey on the secure desktop or when coverage is unknown or insufficient. An approved Broker can take over without a separate UAC prompt. Release the chord before pressing again after a handoff. Set `consume` to false to pass the trigger through to the focused application. Windows-marked injected events do not trigger the stop.

An authorized client can issue [`cu emergency`](ClientEmergency.json). The [physical stop signal](StopSignal.json) travels on the authenticated Broker pipe only. The handshake advertises implementation support. Check status separately for live readiness. Inspect `(cu status).stop`, `(cu status).execution` and the target before an authorized client resumes that stop with `cu resume -Epoch (cu status).epoch`. For a physical or panel stop, the default policy requires the user to select **Reset stop** in the panel and confirm. Optional auto-resume waits at least one second, requires acknowledgement and completed cleanup, and stays blocked on uncertain input.

Old jobs are discarded. Previously submitted actions may still arrive. Active grants keep their original expiry by default. The `revoke` policy revokes elevated grants, and `shutdownBroker` also closes the Broker.
