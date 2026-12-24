using CuaMux.Platform.Windows;
using System.Reflection;
using System.Security.Cryptography;
using CuaMux.Contracts;

namespace CuaMux.Broker;

// Pin both siblings for the lifetime of this broker. Never resolve a program relative to PATH or cwd.
internal sealed class Installation : IDisposable
{
    private readonly List<FileStream> held=[];
    internal string Manager { get; }=WindowsProcesses.Image(HostImage.Client);
    internal string Executor { get; }=WindowsProcesses.Image(HostImage.Executor);

    internal Installation()
    {
        using var manifest=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("Siblings.txt")!);
        var pins=manifest.ReadToEnd().Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach(var image in new[]{Manager,Executor})
            {
                var folder=Path.GetDirectoryName(image)!;
                var stem=Path.GetFileNameWithoutExtension(image);
                var requiredFiles=new[]{stem+".exe",stem+".dll",stem+".deps.json",stem+".runtimeconfig.json",
                    "CuaMux.Contracts.dll","CuaMux.Transport.dll","CuaMux.Platform.dll","CuaMux.Platform.Windows.dll",
                    image==Manager?"CuaMux.Manager.dll":"CuaMux.Driver.dll"};
                if(image==Executor) requiredFiles=[..requiredFiles,"CuaMux.Driver.Windows.dll"];
                foreach(var required in requiredFiles)
                {
                    var input=File.Open(Path.Combine(folder,required),FileMode.Open,FileAccess.Read,FileShare.Read);
                    held.Add(input);
                    Protocol.Require(pins.Contains(Convert.ToHexString(SHA256.HashData(input))+" "+required),"BUILD_MISMATCH");
                }
            }
        }
        catch { Dispose(); throw; }
    }
    public void Dispose() { foreach(var item in held) item.Dispose(); }
}
