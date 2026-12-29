# Linux · 0.5.2-dev

[中文](#中文) · [English](#english) · [使用指南 / Guides](Index.md)

## 中文

Linux 版可以运行 C# 后台和 Qt 面板。命令、权限、会话、队列、设置及日志都由真实后台管理。**默认执行端提供模拟的 Editor 和 Notes。** 可另行运行下方的独立 X11 测试。 `shot` 的测试数据无法作为桌面图像使用。请用 `simulated` 和 `driverReady` 判断能力，模拟任务完成不代表系统收到了输入。

### 构建和试用

在 Linux 原生文件系统的独立源码目录中，用有 `/run/user/<uid>` 和可用 `/proc` 的普通登录账户构建。需要 .NET 10 SDK、C++17 编译器、CMake 3.21 及以上、Ninja、Qt 6.9 及以上的 Core、Gui、Widgets 开发文件、ICO 和对应的桌面平台插件，以及 Python 3.10 以上、Bash、flock。发行版 Qt 使用动态链接。已测 Ubuntu 26.04.1 x64 的 Qt 6.10.2、GCC 15.2 和 .NET SDK 10.0.116。

```bash
bash Scripts/Build-Linux.sh
python3 -B Scripts/CuLinux.py doctor
python3 -B Scripts/CuLinux.py
```

在最后一个命令的终端里逐行发送以下 JSON。第一行打开面板，可以在两条命令间查看状态。没有图形桌面时用 `"gui":"off"`。执行最后一行前请确认这是你自己启动的测试后台。

```jsonl
{"action":"start","gui":"window"}
{"action":"gui","target":"status"}
{"action":"windows"}
{"action":"acquire","target":"Editor"}
{"action":"sessions"}
{"action":"release"}
{"action":"stop","now":true}
```

客户端只在内存中保留凭证。Ctrl+D 结束客户端，后台可能继续运行。重启后台后请打开新客户端并重新取得所需权限。不同 SSH 登录可能连接不同的后台。桌面会话请从对应桌面的终端启动，后台会继承该终端的显示环境。

配置读取项目下的 `Config/Manager.local.json`，设置和日志使用此工作副本。常规试用保留 `desktop.library` 为空。未启用独立测试时填写真实库会返回 `LINUX_DESKTOP_UNSUPPORTED`。未连接桌面的后台收到显示面板的请求时，在 `gui status` 中报告 `DISPLAY_REQUIRED`。无托盘时，收起会退回最小化。

### 验证与边界

```bash
python3 -B Scripts/Test-Linux.py
python3 -B Scripts/Test-Linux.py --platform wayland --atspi --tray
python3 -B Scripts/Test-Linux.py --platform xcb --atspi --tray
```

首条用无显示环境和 Qt 离屏插件。后两条会短暂打开测试窗，分别需要对应的显示服务和插件。可单独省略 `--atspi` 或 `--tray`。这两个选项需要 PyGObject，前者还需 AT-SPI 2，后者需要支持 StatusNotifierItem 的桌面。脚本在独立目录测试，异常退出只作用于本次副本。

- 客户端和后台通过本机 Unix 域套接字通信。面板和执行端使用进程专属的两条通道。校验内核报告的用户、登录会话、程序路径和子进程 PID。只在自己控制的源码及依赖目录运行。
- 常规桌面模式没有开放跨应用输入、系统全局急停、提权、系统通知横幅或音效。
- 已测 GNOME Wayland 与 XWayland。原生 Xorg、其他桌面、实际读屏听感、输入法与系统混合缩放仍待验证。

### 独立 X11 联调

[测试脚本](../Scripts/Test-X11.py)创建一次性 Xvfb 显示、Xfwm4 窗口管理器和 GTK 测试窗，运行真实后台及 Linux 执行端。只在该显示内投递输入。使用上面的构建环境，另需 GCC、X11 头文件、libxcb、libxcb-res、libxcb-keysyms 开发包、Xvfb、xauth、xprop、Xfwm4、XTest、D-Bus、AT-SPI、GdkPixbuf、Python GI 和 GTK 3。使用普通用户。

```bash
bash Scripts/Build-Linux.sh --x11
python3 -B Scripts/Test-X11.py /absolute/path/to/libcua_driver_sdk.so
```

库取自 npm 包 `@trycua/cua-driver-linux-x64-gnu@0.87.0`。仅加载 [Linux 适配器](../Source/Platforms/Linux/CuaMux.Driver.Linux/LinuxDriver.cs)中固定 SHA-256 的文件。测试不修改个人配置。窗口坐标按 X11 客户区物理像素计算，不含 Xfwm4 边框。

脚本用 XTest 触发独立显示上的 `Ctrl+Shift+F10`。该模式保留 F10，拒绝通过 CuaMux 发送。已验证正在等待的点击和后续输入会被挡住。实体热键、锁屏恢复、用户的 Xorg、XWayland 和 Wayland 输入均未开放。虚拟指针、控件滚动及独立按住也未开放。

## English

The Linux build runs the C# Manager and the native Qt panel. The Manager handles real sessions, permissions, queues, settings and audit logs. **The default executor is simulated.** See the separate X11 test below. Its Editor and Notes targets and binary capture fixtures do not represent your desktop. Inspect `simulated` and `driverReady` before interpreting results.

### Build and run

Use an ordinary login with a private runtime directory under `/run/user`, readable procfs and a separate native Linux checkout. Install .NET 10 SDK, a C++17 compiler, CMake 3.21+, Ninja, dynamically linked Qt 6.9+ Core, Gui and Widgets development files, ICO and desktop platform plugins, Python 3.10+, Bash and flock. The tested system used Ubuntu 26.04.1 x64, Qt 6.10.2, GCC 15.2 and .NET SDK 10.0.116.

```bash
bash Scripts/Build-Linux.sh
python3 -B Scripts/CuLinux.py doctor
python3 -B Scripts/CuLinux.py
```

Enter the [JSON commands](#构建和试用) one line at a time in the same terminal. Use `"gui":"off"` without a display. The last command shuts down the test Manager. Ctrl+D only ends the client. Credentials stay in memory. Start a new client and obtain fresh permissions after a Manager restart. Separate SSH logins may use different instances. To use a desktop, start the Manager from a terminal in that desktop session.

Use a separate checkout for local settings and logs. Leave `desktop.library` unset in `Config/Manager.local.json`. Outside the isolated test, a real library setting returns `LINUX_DESKTOP_UNSUPPORTED`. A GUI request without a display reports `DISPLAY_REQUIRED` through GUI status. With no tray, hiding the panel minimizes it.

### Verification and limits

Run the [test commands](#验证与边界) for headless and offscreen checks, then for available desktop plugins. Desktop tests open temporary windows. Both optional flags require PyGObject. Use `--atspi` for AT-SPI 2 and `--tray` on a desktop with a StatusNotifierItem watcher. Failure tests target only an isolated copy.

Local Unix sockets use kernel peer credentials, login sessions and executable paths. Both private channels for each child require its exact PID. Use a trusted checkout and dependencies. The normal desktop build does not enable cross-application input, system-wide stop keys, elevation, notification banners or audio. GNOME Wayland and XWayland were tested. Native Xorg, other desktops, screen reader speech, input methods and mixed system scaling still need verification.

### Isolated X11 test

Run the [two commands above](#独立-x11-联调) as an ordinary user. Also install GCC, X11 headers, the libxcb, libxcb-res and libxcb-keysyms development packages, Xvfb, xauth, xprop, Xfwm4, XTest, D-Bus, AT-SPI, GdkPixbuf, Python GI and GTK 3. Pass the absolute path to `libcua_driver_sdk.so` from the npm package `@trycua/cua-driver-linux-x64-gnu@0.87.0`. The [Linux adapter](../Source/Platforms/Linux/CuaMux.Driver.Linux/LinuxDriver.cs) checks the pinned SHA-256.

The script runs the real Manager and executor against a GTK fixture with its own Xvfb display, Xfwm4 and temporary configuration. Coordinates refer to client pixels excluding the Xfwm4 frame. The test reserves F10 and uses XTest to verify that `Ctrl+Shift+F10` stops a pending click and blocks new input. The test does not establish physical hotkey coverage, lock recovery or input support for a user’s Xorg, XWayland or Wayland session. Virtual pointers, control scrolling and independent down/up actions remain unavailable on Linux.
