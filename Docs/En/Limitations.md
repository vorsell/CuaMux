# Known limitations

[Guides](../Index.md) · [简体中文](../Cn/Limitations.md)

These observations cover Windows x64, CuaMux 0.5.1-dev and Driver 0.76.8. Findings for a specific test window apply to that environment.

| Area | Current boundary | Guidance |
| --- | --- | --- |
| Separate down and up | CuaMux rejects `keyDown`, `keyUp`, `mouseDown` and `mouseUp` with `UNSUPPORTED` before dispatch | A full key press or drag is available. Holding across commands is unavailable |
| Scrolling | `scrollControl` returns `UNSUPPORTED`. Background coordinate scrolling returned `BackgroundUnavailable` on the standard WinForms test window | If foreground input is acceptable, check focus and use `scroll -Foreground`. There is no automatic switch |
| Pointer combinations | Moving the pointer requires foreground input. Only a foreground Ctrl plus coordinate left click supports a modifier. A wheel action uses one direction | See [input](Input.md). Triple clicks, modified drags and modified double clicks cannot be expressed as a single action |
| Coordinates and batches | Screenshot pixels require a valid frame. Batches allow up to 32 steps with four captures by default and 4 MiB total | Split decisions across batches. The window lock does not span batches |
| Control visibility | Some applications expose only window chrome. A read-only test field advertised `set_value` without a reliable editable flag | Check state and capture the actual value again. No match on an incomplete tree cannot establish absence |
| Comparing snapshots | `diff` compares cached trees or subtrees. Duplicate controls can be indistinguishable. Reparenting can appear as removal and addition | Check `ambiguous`, paths and [control details](Accessibility.md) |
| Emergency stop | An already dispatched long drag may end after the stop | Verify position and application state before [resuming](Operations.md). Avoid replaying unconfirmed input |
| Moving between displays | When you move the panel to a smaller display, controls can scale while the window remains larger than the available area | Shrink the window before moving it or maximize it on the destination display |
| Grant table focus | The first cell can report focus through UI Automation while Cancel has keyboard focus | From Cancel, press Shift+Tab to enter the table and Ctrl+Tab to leave it. For automation, verify keyboard focus inside the grid before identifying the active cell |
