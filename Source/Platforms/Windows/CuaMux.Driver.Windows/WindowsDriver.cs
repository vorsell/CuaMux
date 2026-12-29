using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using CuaMux.Contracts;
using CuaMux.Platform.Windows;

namespace CuaMux.Driver;

// Only the executor selects the native loader and window integration.
public static class WindowsDriver
{
    private const string Hash = "46839334D3EC05076390880EEB686B8B8367695CC53B6AB7804A6ACB8EA3AB96";
    public static DriverSession Open(string file) => new(file,LoadVerified);
    public static DesktopAdapter CreateAdapter(DriverSession session,Privilege privilege)
    {
        Protocol.Require(privilege==LocalPipes.CurrentPrivilege() && privilege is Privilege.Standard or Privilege.Elevated,
            "WRONG_PEER");
        return new(session, WindowsDesktop.Instance, new WindowsDesktopTools(), privilege==Privilege.Elevated);
    }

    private static nint LoadVerified(string file)
    {
        Protocol.Require(Path.IsPathFullyQualified(file) && !file.StartsWith(@"\\") && File.Exists(file), "DRIVER_MISSING");
        using var source = File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        using (var pe = new PEReader(source, PEStreamOptions.LeaveOpen))
            Protocol.Require(pe.PEHeaders.CoffHeader.Machine == Machine.Amd64 && RuntimeInformation.ProcessArchitecture == Architecture.X64,
                "DRIVER_ARCH");
        source.Position = 0;
        Protocol.Require(Convert.ToHexString(SHA256.HashData(source)) == Hash, "DRIVER_HASH");
        return NativeLibrary.Load(Path.GetFullPath(file), typeof(DriverSession).Assembly,
            DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32);
    }
}
