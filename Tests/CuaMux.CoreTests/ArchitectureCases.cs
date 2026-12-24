using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Xml.Linq;
using CuaMux.Contracts;
using CuaMux.Driver;
using CuaMux.Manager;
using CuaMux.Panel.Core;
using CuaMux.Platform;
using CuaMux.Transport;

namespace CuaMux.CoreTests;

internal static class ArchitectureCases
{
    internal static void CheckDependencies()
    {
        Verify(typeof(Protocol));
        Verify(typeof(IDesktopState),"Contracts");
        Verify(typeof(ExecutionGate),"Contracts");
        Verify(typeof(DesktopAdapter),"Contracts","Platform","Transport");
        Verify(typeof(StopListeners),"Contracts","Platform","Transport");
        Verify(typeof(IPanelConnection),"Contracts");
        Console.WriteLine("PASS neutral project references, frameworks and native imports");
    }

    private static void Verify(Type marker,params string[] dependencies)
    {
        var assembly=marker.Assembly;
        var name=assembly.GetName().Name!;
        var allowed=dependencies.Select(d=>"CuaMux."+d).ToHashSet(StringComparer.Ordinal);
        void Require(bool ok,string problem)
        {
            if(!ok) throw new InvalidOperationException(name+": "+problem);
        }
        void Reference(string reference)
        {
            if(reference.StartsWith("CuaMux.",StringComparison.Ordinal))
                Require(allowed.Contains(reference),"unexpected reference to "+reference);
            Require(!reference.StartsWith("System.Windows.Forms",StringComparison.Ordinal) &&
                reference is not ("PresentationFramework" or "PresentationCore" or "System.Drawing.Common" or
                    "Microsoft.Win32.Registry" or "System.Security.Principal.Windows"),"platform assembly "+reference);
        }

        Require(assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName==".NETCoreApp,Version=v10.0" &&
            assembly.GetCustomAttribute<TargetPlatformAttribute>()==null,"must target plain net10.0");
        foreach(var reference in assembly.GetReferencedAssemblies()) Reference(reference.Name!);
        foreach(var type in assembly.GetTypes())
        foreach(var method in type.GetMethods(BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly))
        {
            if(method.GetCustomAttribute<DllImportAttribute>() is not {} native) continue;
            Require(type==typeof(Native) && native.Value=="cua_driver_sdk","platform import in "+type.FullName);
        }

        // A project edge can change the build even when the compiler has not emitted a reference yet.
        string source=Path.GetFullPath("../../../../Source",AppContext.BaseDirectory);
        var project=XDocument.Load(Path.Combine(source,name,name+".csproj"));
        foreach(var edge in project.Descendants("ProjectReference"))
        {
            string target=Path.GetFileNameWithoutExtension(((string?)edge.Attribute("Include")??"").Replace('\\','/'));
            Require(allowed.Contains(target),"unexpected project reference to "+target);
        }
        Require(!project.Descendants("FrameworkReference").Any(),"additional framework");
    }
}
