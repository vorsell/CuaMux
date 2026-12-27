using System.Diagnostics;
using CuaMux.Contracts;
using CuaMux.Platform.Windows;

namespace CuaMux.Client;

// The installation selects the fixed sibling image. A caller cannot supply paths,
// plugin directories, or a different image for a specific request.
internal static class PanelLauncher
{
    internal static Process Start()
    {
        string image = WindowsProcesses.Image(HostImage.Panel);
        string root = Path.GetDirectoryName(image)!;
        Protocol.Require(File.Exists(image), "PANEL_MISSING");
        bool managed = File.Exists(Path.Combine(root, "CuaMux.Panel.dll"));
        if (managed)
        {
            Protocol.Require(File.Exists(Path.Combine(root, "CuaMux.Panel.runtimeconfig.json")) &&
                !File.Exists(Path.Combine(root, "Qt6Core.dll")) && !File.Exists(Path.Combine(root, "qt.conf")),
                "PANEL_MISSING");
        }
        else
        {
            // Avoid launching the native image into a missing-DLL system dialog.
            foreach (string file in new[] { "Qt6Core.dll", "Qt6Gui.dll", "Qt6Widgets.dll", "qt.conf",
                "platforms/qwindows.dll", "imageformats/qico.dll", "Languages/En.json", "Assets/Icons/Idle.ico" })
                Protocol.Require(File.Exists(Path.Combine(root, file)), "PANEL_MISSING");
        }
        Protocol.Require(LocalPipes.CurrentPrivilege() == Privilege.Standard, "PANEL_PRIVILEGE");
        var start = new ProcessStartInfo(image, "--panel")
        {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true
        };
        if (!managed)
        {
            // The native panel ships its own QPA and image plugins next to qt.conf.
            start.Environment.Remove("QT_PLUGIN_PATH");
            start.Environment.Remove("QT_QPA_PLATFORM_PLUGIN_PATH");
            start.Environment["QT_QPA_PLATFORM"] = "windows";
        }
        return Process.Start(start) ?? throw new ProtocolException("PANEL_FAILED");
    }
}
