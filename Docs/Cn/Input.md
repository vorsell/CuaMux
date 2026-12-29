# 截图、输入、等待与批次

[使用指南](../Index.md) · [English](../En/Input.md)

先[绑定普通测试窗口](Usage.md)。下面的输入示例会实际操作目标。先看图、确认目标和坐标，再执行所需的一条。

## 取得可用截图

```powershell
$pic = cu shot -Preset medium
$pic.frame
$pic.frameActionable
$pic.base64.Length
```

默认只返回内存数据，控制台隐藏长图像字段。`-Save` 写入 `Screenshots/` 或配置的 `screenshotsDirectory`，返回 `path`。加 `-PassThru` 同时保留 `base64`。自选文件可用 `cu shot -Save -Target ./captures/check.png`，自动创建父目录，拒绝覆盖已有文件。

| 选项 | 实际效果 |
| --- | --- |
| `-Region 10,20,320,180` | 从原图的横坐标 10、纵坐标 20 开始，先裁剪宽 320、高 180 的区域 |
| `-Preset small`、`medium`、`large` | 等比缩小，最大边依次为 640、1280、1920。也可单独用 `-MaxDimension` 指定 32 至 8192，默认 8192 |
| `-Format jpeg -Quality 85 -Cursor` | 包含指针，输出 JPEG，质量为 1 至 100。默认 PNG。后缀须与格式一致，附件最多 4 MiB |

## 按图操作

下例使用返回图片的像素坐标。查看器另做缩放时，先还原到图片本身的坐标。CuaMux 会自动处理裁剪偏移和缩放，按该像素覆盖区域的中心点击。小目标旁边有其他按钮时，建议用 `-Region` 裁剪目标附近的原图，保留原始分辨率。

`frameToWindow` 可用于核对换算结果。传 `-Frame` 按图点击时，无需手动加偏移或乘比例。若 `frameActionable` 为假，检查 `frameActionableReason`。

```powershell
$x = [int](Read-Host 'X')
$y = [int](Read-Host 'Y')
if ($pic.frameActionable) {
    $after = cu click -Frame $pic.frame.id -X $x -Y $y -AfterShot
    $after.frame
}
```

默认采用宽松模式。`cu click -Space client -X 80 -Y 60` 以客户区左上角为原点，排除标题栏和边框。`window` 使用整窗左上角，`screen` 使用虚拟桌面物理像素，副屏可为负。`normalized` 将 0 到 1 映射至整窗的首尾像素。上述四种坐标在宽松模式下可以省略 `-Frame`，CuaMux 不会自动截图。默认坐标系 `screenshot` 始终需要 `-Frame`，原点位于所返回图片的左上角。

**新窗口第一次用后台坐标操作前**，建议在同一会话先执行一次 `cu shot`，局部截图也可以。Windows Driver 0.87.0 在未截图或仅执行过 `cu tree` 时，实测 `client` 单击、双击和拖动都返回 [`ScreenshotContextMissing`](Results.md#截图上下文缺失)。已有截图后，三项均可省略 `-Frame`。若操作已返回错误，先核对目标状态，避免重复输入。见[已知限制](Limitations.md)。

在设置 → 操作 → 坐标与截图中选择 `input.frameMode`。`strict` 要求所有坐标输入带帧，`custom` 分别控制上述四种坐标。显式传入失效帧时，任何模式都会拒绝。`cu shot -FrameMaxAgeSeconds 15` 限制单图操作时间，默认沿用 `input.frameMaxAgeSeconds`。0 表示不随时间过期。

一张图是否可操作取决于引用是否仍有效。新截图替换同一绑定的旧帧，同窗写入也会使旧帧失效。与写入重叠的截图可能仍有图像，但 `frameActionable=false`。投递前还会复核窗口、权限和帧。前台坐标操作还会检查落点是否落在目标窗口，拖动会检查起点和终点。即使引用有效，应用自身也可能已更新画面。`-AfterShot` 在本次操作后再截图，下一次可使用新的 `$after.frame.id`。用[控件引用](Accessibility.md)点击无需截图。

| 动作 | 在当前绑定上的用法 |
| --- | --- |
| 单击、双击 | `cu click -Frame $f -X 80 -Y 60 -Button right` 支持 `left`、`middle`、`right`。`cu doubleClick -Frame $f -X 80 -Y 60` 发一次左键双击。带修饰键仅支持前台坐标左键单击加 `-Modifiers ctrl` |
| 移针、拖动 | `cu movePointer -Foreground -Frame $f -X 80 -Y 60` 只走前台。`cu drag -Frame $f -X 80 -Y 60 -ToX 160 -ToY 60 -DurationMs 500` 的起终点使用同一坐标系，时长 0 至 10000 毫秒 |
| 滚轮 | `cu scroll -Foreground -Frame $f -X 80 -Y 60 -Direction down -Amount 3` 每次一个方向，支持 `up`、`down`、`left`、`right`，数量 1 至 50 |
| 控件滚动 | `cu scrollControl -Snapshot $tree.snapshot -Element $node.id -Direction down -Amount 3` 后台投递到当前可操作控件。方向和数量同滚轮。省略数量时为 3。再次操作前重新采集控件树 |
| 键盘 | `cu type -Text 'sample'` 发送文本。`cu press -Key Z -Modifiers ctrl` 发送一次组合键，支持 `ctrl`、`shift`、`alt`、`win`。键名使用字母、数字或下划线，具体键由 Driver 识别 |

表中的 `$f` 表示每次操作前核对过的 `frame.id`。发送输入后先确认结果。`dispatch=sent` 只表示已经投递。

## 焦点与等待

- 默认尝试后台输入，失败不会切换到前台。`-Foreground` 等目标获得焦点后发前台输入，需要主动切换时先单独 `cu activate`。`-WaitForFocus` 只增加焦点条件。`-WaitForPointerInside` 要求鼠标位于未被遮挡的客户区。两条件可组合。
- `cu waitFocus` 和 `cu waitPointerInside` 单独等待。若要求条件在输入时成立，直接给输入命令加条件。等待输入时检测到窗口移动、大小、DPI 或状态变化会拒绝那一步，收到 `TARGET_CHANGED` 后重新核对。
- `cu waitChange -Region 10,20,320,180` 等待画面变化。`cu waitStable -Samples 3` 等连续采样稳定，可指定 2 至 100 次。画面稳定不能证明某个按钮已出现。`-IntervalMs` 为 20 至 10000 毫秒，常规命令 `-TimeoutMs` 默认 15000，最多 300000。

## 一个批次

```powershell
$steps = @(
    @{action='waitFocus'}
    @{action='wait'; delayMs=200}
    @{action='capture'; maxDimension=640}
)
$receipt = cu run -Steps $steps -TimeoutMs 5000
$receipt.taskId
```

`cu run -Steps $steps` 默认最多 32 步、4 张图、合计 4 MiB。`batch.maxSteps`、`maxCaptures` 和 `maxTotalMiB` 分别调整上限。`wait` 是批次内延时。`-AfterShot` 追加一次截图，占一步和一张图，不能和 `close` 合用。

写入、`capture`、`tree` 或 `probe` 后的步骤不能继续引用批次外传入的帧或控件，否则预检返回 `STALE_REFERENCE`。需要根据新图或新树决定下一步时，先取回结果再发下一批。两批之间其他调用方可能操作窗口。失败或取消后查[任务回执](Results.md)，已经执行的步骤不会回滚。

批次内可用 `frame='latest'` 引用本批最近一张仍有效的图，写入后需要重新采集才能再次使用该引用。

```powershell
$steps = @(
    @{ action='capture'; maxDimension=720 }
    @{ action='wait'; delayMs=250 }
    @{ action='capture'; maxDimension=720; format='jpeg' }
)
$r = cu run -Steps $steps -Save -Directory ./Screenshots/Review -BaseName Step -Digits 3
$r.captures | Select-Object step, number, path, actionable, saveError
```

同目录同基础名默认从已有最大序号继续。`-StartIndex 8` 指定起点并跳过已用编号。`-Target` 仅用于单图。用 `-Queue` 时，等完成后通过 `cu task -Id $job.taskId -Save` 保存。重新取回不会重放批次。返回内存数据时，单图读 `base64`，多图读 `captures[i].base64`。`actionable` 反映完成时状态，实际操作时仍会复核。
