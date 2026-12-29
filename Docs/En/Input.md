# Screenshots, input, waits and batches

[Guides](../Index.md) · [简体中文](../Cn/Input.md)

[Bind a disposable standard window](Usage.md). Input examples operate the real target. Inspect the image and coordinates before choosing a single action.

## Capture a frame

```powershell
$pic = cu shot -Preset medium
$pic.frame
$pic.frameActionable
$pic.base64.Length
```

By default, image bytes stay in memory. The console preview hides the large image field. `-Save` writes to `Screenshots/` or the configured `screenshotsDirectory` and returns `path`. Add `-PassThru` to keep `base64` too. `cu shot -Save -Target ./captures/check.png` creates parent directories and refuses to overwrite an existing file.

| Option | Effect |
| --- | --- |
| `-Region 10,20,320,180` | Crop a 320 by 180 area starting at x=10, y=20 on the source image before scaling |
| `-Preset small`, `medium`, `large` | Scale down proportionally to a longest side of 640, 1280 or 1920. Alternatively use `-MaxDimension` from 32 to 8192, default 8192 |
| `-Format jpeg -Quality 85 -Cursor` | Include the pointer and encode as JPEG with quality 1–100. PNG is the default. Match the file extension to the format. Attachments are limited to 4 MiB |

## Act on the image

Use pixel coordinates from the returned image at its actual size, even if the viewer scales it. CuaMux accounts for cropping and resizing and clicks the center of the area covered by that pixel. For small targets close to other controls, use `-Region` to crop around the target at native resolution.

Use `frameToWindow` to inspect the conversion. When clicking in screenshot coordinates with `-Frame`, pass the image coordinates directly. If `frameActionable` is false, check `frameActionableReason`.

```powershell
$x = [int](Read-Host 'X')
$y = [int](Read-Host 'Y')
if ($pic.frameActionable) {
    $after = cu click -Frame $pic.frame.id -X $x -Y $y -AfterShot
    $after.frame
}
```

In the default loose mode, four coordinate spaces allow you to omit `-Frame`. `cu click -Space client -X 80 -Y 60` measures from the client area, excluding title bar and borders. `window` starts at the outer window origin. `screen` uses physical virtual desktop pixels, including negative values on secondary displays. `normalized` maps 0–1 to the first and last window pixels. Omitting a frame takes no extra screenshot. The default space `screenshot` always requires `-Frame` and starts at the top left of the returned image.

**Before the first background coordinate action on a new window**, run `cu shot` in the same session. A cropped capture also works. With Windows Driver 0.87.0, clicks, double clicks and drags in `client` coordinates returned [`ScreenshotContextMissing`](Results.md#missing-screenshot-context) on a fresh window, even after `cu tree`. All three worked without `-Frame` after a capture. Check the target state before retrying a failed action to avoid duplicate input. See [known limitations](Limitations.md).

Use `input.frameMode` in Settings → Actions. `strict` requires a frame for all coordinate actions. `custom` controls each of the four direct spaces. Every mode rejects an explicitly supplied stale frame. `cu shot -FrameMaxAgeSeconds 15` sets a per-image age limit, overriding `input.frameMaxAgeSeconds`. Zero disables age expiry.

A new capture replaces this binding's previous frame. A write to the same window invalidates old frames. An overlapping capture can still yield an image with `frameActionable=false`. CuaMux rechecks the target, permission and frame before dispatch. Foreground coordinate actions also check that the point hits the target window, including both endpoints for a drag. The application can change its content even when the reference remains valid. `-AfterShot` appends a capture so the next command can use the new `$after.frame.id`. [Control clicks](Accessibility.md) need no screenshot.

| Action | Usage on the current binding |
| --- | --- |
| Click or double-click | `cu click -Frame $f -X 80 -Y 60 -Button right` accepts `left`, `middle` or `right`. `cu doubleClick -Frame $f -X 80 -Y 60` sends one left double-click. The only modified click is a foreground coordinate left click with `-Modifiers ctrl` |
| Move or drag | `cu movePointer -Foreground -Frame $f -X 80 -Y 60` is foreground only. `cu drag -Frame $f -X 80 -Y 60 -ToX 160 -ToY 60 -DurationMs 500` uses the same space for both points and accepts 0–10000 ms |
| Scroll | `cu scroll -Foreground -Frame $f -X 80 -Y 60 -Direction down -Amount 3` uses one direction per call, `up`, `down`, `left` or `right`, and 1–50 units |
| Scroll a control | `cu scrollControl -Snapshot $tree.snapshot -Element $node.id -Direction down -Amount 3` targets a current actionable control in the background. Same directions and range as scroll. Defaults to 3 units. Refresh the tree before the next control action |
| Keyboard | `cu type -Text 'sample'` sends text. `cu press -Key Z -Modifiers ctrl` sends one chord. Modifiers are `ctrl`, `shift`, `alt` and `win`. Key names use letters, digits and underscores. Driver support depends on the key |

Use a freshly checked `frame.id` for `$f` in each example. Check the actual outcome. `dispatch=sent` only confirms dispatch.

## Focus and waits

- The default route tries background input and never switches to the foreground on failure. `-Foreground` waits for focus and then sends foreground input. Request focus separately with `cu activate`. `-WaitForFocus` adds only a focus condition. `-WaitForPointerInside` requires the pointer in the unobstructed client area. Both conditions can be combined.
- `cu waitFocus` and `cu waitPointerInside` observe independently. To require the condition at input time, attach it to the input command. A change in position, size, DPI or state while waiting for input cancels that step. Recheck the target after `TARGET_CHANGED`.
- `cu waitChange -Region 10,20,320,180` waits for a visual change. `cu waitStable -Samples 3` waits for stable samples, with a count of 2–100. Stable pixels cannot prove that a particular control appeared. `-IntervalMs` accepts 20–10000 ms. The usual `-TimeoutMs` is 15000, up to 300000.

## Run a batch

```powershell
$steps = @(
    @{action='waitFocus'}
    @{action='wait'; delayMs=200}
    @{action='capture'; maxDimension=640}
)
$receipt = cu run -Steps $steps -TimeoutMs 5000
$receipt.taskId
```

`cu run -Steps $steps` defaults to 32 steps, four captures and 4 MiB total. Configure `batch.maxSteps`, `batch.maxCaptures` and `batch.maxTotalMiB`. A `wait` step delays the batch. `-AfterShot` appends a capture and consumes both a step and a capture slot. It cannot follow `close`.

After a write, `capture`, `tree` or `probe`, later steps cannot reuse external frame or control references. Preflight rejects this with `STALE_REFERENCE`. If a decision needs the new image or tree, inspect the result before the next batch. Another caller can act between batches. Check [task receipts](Results.md) after failure or cancellation. Completed steps remain in effect.

Use `frame='latest'` to reference the last valid image captured within this batch. Capture again after a write before using that reference.

```powershell
$steps = @(
    @{ action='capture'; maxDimension=720 }
    @{ action='wait'; delayMs=250 }
    @{ action='capture'; maxDimension=720; format='jpeg' }
)
$r = cu run -Steps $steps -Save -Directory ./Screenshots/Review -BaseName Step -Digits 3
$r.captures | Select-Object step, number, path, actionable, saveError
```

The client continues after the highest matching number for this base name. `-StartIndex 8` requests a starting number and skips existing files. `-Target` accepts one image. With `-Queue`, save after completion using `cu task -Id $job.taskId -Save`. Fetching again does not replay the steps. In memory, use `base64` for a single image and `captures[i].base64` for multiple images. `actionable` is evaluated at completion. Dispatch checks the frame again.
