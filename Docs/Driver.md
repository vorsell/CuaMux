# CuaMux · Windows Driver

[中文](#中文) · [English](#english) · [PowerShell](#powershell) · [使用指南 / Guides](Index.md)

## 中文

**仅在需要操作真实窗口时安装。** [离线示例](../Protocol/Examples/README.md#客户端离线示例)使用模拟执行端。当前支持 Windows x64，CuaMux 直接加载 [TryCua 的 Windows 平台包](https://registry.npmjs.org/@trycua%2fcua-driver-win32-x64-msvc/0.87.0)中的 `cua_driver_sdk.dll`。无需安装 Node.js、npm 或修改 `PATH`。

1. 按 [README](../README.md#从源码开始) 构建 Release。在同一个普通权限的 PowerShell 7 窗口里，从项目根目录运行下方[下载与验证命令](#powershell)。需要 Windows 自带的 `tar.exe`。
2. 下载脚本核对压缩包的 SHA-512 和 DLL 的 SHA-256，只解出 DLL。首次运行会创建 `Config/Manager.local.json`。如果文件已存在，请把输出中的 `desktop.library` 路径合并到已有的 `desktop` 对象，保留其他字段。路径必须是本地绝对路径，项目搬家后记得更新。`Tools/` 和本机配置已被 Git 忽略。
3. 修改路径后需重启**后台**。如果已经有实例在运行，先确认没有会话在使用它，再从「运行管理」重启后台。只重启面板或应用运行时设置不会重载 DLL。
4. 运行下方[启动检查](#verify)。预期 `online=True`、`simulated=False`、`executorReady=True`、`driverReady=True`。`cu wake` 会唤醒执行端，无需读取窗口内容或发送输入。执行端空闲回收后可以再次唤醒。`cu wake` 需要运行管理权，首次启动者在默认设置下自动获得。
5. 用 `cu windows` 列出窗口，按 PID 和权限确认目标，再参考[窗口与控件操作](../Protocol/Examples/README.md#普通执行端)。需要面板时用 `cu gui show`。仅在确认该实例可以退出时运行 `cu stop`。

[Windows 加载器](../Source/Platforms/Windows/CuaMux.Driver.Windows/WindowsDriver.cs)检查 x64 架构和 DLL 哈希，[Driver 会话](../Source/CuaMux.Driver/DriverSession.cs)核对导出符号、ABI 和必需工具。请使用 **0.87.0**。从旧版升级时，请保留原 DLL，重新构建后将 `desktop.library` 指向新版本。当前构建只接受新版本的固定哈希。遇到 `DRIVER_MISSING` 检查文件和路径，`DRIVER_ARCH` 检查进程与 DLL 架构，`DRIVER_HASH` 检查包和版本。要切回模拟执行端，移除 `desktop.library` 或设为 `null` 后重启后台。加载失败不会自动切换到模拟端。

## English

**Install the driver only for real windows.** The [offline example](../Protocol/Examples/README.md#english) uses a mock executor. On Windows x64, CuaMux loads `cua_driver_sdk.dll` directly from [TryCua’s Windows package on npm](https://registry.npmjs.org/@trycua%2fcua-driver-win32-x64-msvc/0.87.0). You do not need Node.js, npm or a `PATH` change.

1. [Build Release](../README.md#build-from-source). Run the [download block](#powershell) from the project root in a non-elevated PowerShell 7 session. It uses Windows `tar.exe`.
2. The block checks the archive’s SHA-512 and the DLL’s SHA-256 and extracts only the DLL. It creates `Config/Manager.local.json` if absent. For an existing file, merge the printed `desktop.library` value into the `desktop` object and keep your other settings. Use an absolute local path. Update it if you move the project. Git ignores both `Tools/` and the local configuration.
3. A path change requires a **Manager restart**. If an instance is running, check that no sessions depend on it before restarting it from **Runtime**. Restarting just the panel or applying runtime settings will not reload the DLL.
4. Run the [startup check](#verify) below. Expect `online=True`, `simulated=False`, `executorReady=True` and `driverReady=True`. The `cu wake` command starts the executor without reading window contents or sending input. Run it again after idle retirement. This command requires runtime management rights, assigned by default to the first client.
5. Use `cu windows` to list targets. Check the PID and privilege before following the [desktop examples](../Protocol/Examples/README.md#windows-desktop-executor). Use `cu gui show` for the panel and `cu stop` only when you can safely stop this instance.

The [Windows loader](../Source/Platforms/Windows/CuaMux.Driver.Windows/WindowsDriver.cs) checks the x64 architecture and DLL hash. The [Driver session](../Source/CuaMux.Driver/DriverSession.cs) verifies the exports, ABI and required tools. Use **0.87.0**. When upgrading, keep the previous DLL, rebuild CuaMux and point `desktop.library` at the new file. This build only accepts the pinned hash for the new version. For `DRIVER_MISSING` check the local path, for `DRIVER_ARCH` check that the process and DLL are x64, and for `DRIVER_HASH` check the package and version. To return to simulation, remove `desktop.library` or set it to `null` and restart the Manager. A load failure never silently selects the mock.

## PowerShell

下载并校验 · Download and verify · `@trycua/cua-driver-win32-x64-msvc@0.87.0`

```powershell
& {
    $ErrorActionPreference = 'Stop'
    $dir = Join-Path (Get-Location).Path 'Tools/CuaDriver/0.87.0-win-x64'
    $archive = Join-Path $dir 'driver.tgz'
    $dll = Join-Path $dir 'package/cua_driver_sdk.dll'
    $url = 'https://registry.npmjs.org/@trycua/cua-driver-win32-x64-msvc/-/cua-driver-win32-x64-msvc-0.87.0.tgz'
    $integrity = 'XddrvG/B436bdTUfX5WywswWbruPyhAACmSso0Lf1oERXJmoiiYh+aSebJkWtfN5+9cf5bXqXgLSbUm0PkuQwA=='
    $expected = '46839334D3EC05076390880EEB686B8B8367695CC53B6AB7804A6ACB8EA3AB96'

    if (!(Test-Path -LiteralPath './CuaMux.slnx')) { throw 'Run from the CuaMux root.' }
    if (!(Test-Path -LiteralPath $dll)) {
        [void][IO.Directory]::CreateDirectory($dir)
        Invoke-WebRequest -Uri $url -OutFile $archive
        $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA512).Hash
        if ($hash -ne [Convert]::ToHexString([Convert]::FromBase64String($integrity))) {
            throw 'Archive checksum mismatch.'
        }
        tar.exe -xzf $archive -C $dir package/cua_driver_sdk.dll
        if ($LASTEXITCODE -ne 0) { throw 'Could not extract driver.' }
    }
    if ((Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash -ne $expected) {
        throw 'DLL checksum mismatch.'
    }

    $file = './Config/Manager.local.json'
    $json = @{ desktop = @{ library = $dll } } | ConvertTo-Json -Depth 3
    if (Test-Path -LiteralPath $file) {
        'Existing configuration unchanged. Merge desktop.library manually.'
        $json
    } else {
        $json | Out-File -LiteralPath $file -Encoding utf8 -NoClobber
        "Created $file"
    }
}
```

## Verify

启动检查 · Startup check

```powershell
Import-Module ./Scripts/Cu.psm1
cu start -Gui off | Out-Null
cu wake | Select-Object online, simulated, executorReady, driverReady
```
