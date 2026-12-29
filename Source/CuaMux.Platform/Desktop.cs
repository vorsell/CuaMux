using System.Diagnostics;
using CuaMux.Contracts;

namespace CuaMux.Platform;

// An inaccessible or unverified input desktop must block dispatch.
public interface IDesktopState
{
    bool InputAccessible();
    void ValidateStep(ClientStep step) { }
    int ForegroundPid();
    Privilege ForegroundPrivilege();
}

// The host supplies the executable policy. The manager selects only a local alias.
public interface IApplicationLauncher
{
    void Validate(string path);
    Process Start(string path, IReadOnlyList<string> arguments);
}
