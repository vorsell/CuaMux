using System.Diagnostics;
using CuaMux.Contracts;

namespace CuaMux.Platform.Windows;

// Only host constants identify sibling programs. Never accept a program name from the wire.
public enum HostImage { Client, Panel, Executor, MockExecutor, Broker }

public static class WindowsProcesses
{
    public static string Image(HostImage image)
    {
        var name = "CuaMux." + image;
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        return Path.GetFullPath(Path.Combine(current.FullName, "../..", name, current.Name, name + ".exe"));
    }

    public static bool IsTransientReplace(IOException error) => (error.HResult & 0xffff) is 32 or 33 or 1175;
}

public sealed class WindowsApplicationLauncher : IApplicationLauncher
{
    public void Validate(string path)
    {
        Protocol.Require(!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
            !path.StartsWith(@"\\") && !path.StartsWith("//") &&
            Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase) &&
            !path.Any(char.IsControl) && File.Exists(path), "INVALID_APPLICATION");
    }

    public Process Start(string path, IReadOnlyList<string> arguments)
    {
        Validate(path);
        var info=new ProcessStartInfo(path){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(path)!};
        foreach(var arg in arguments) info.ArgumentList.Add(arg);
        return Process.Start(info)??throw new ProtocolException("LAUNCH_FAILED");
    }
}
