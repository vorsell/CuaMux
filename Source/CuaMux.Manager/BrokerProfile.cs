using CuaMux.Platform;
using CuaMux.Contracts;

namespace CuaMux.Manager;

// A single bootstrap record on the private signal pipe, never a client method.
// The executor still checks the pinned driver hash, architecture and native ABI.
public sealed record BrokerStartup(string Library,EmergencyStopSettings EmergencyStop);
public sealed record BrokerProfile(Scope Scope,BrokerStartup Startup)
{
    public BrokerStartup Verify(Scope expected)
    {
        Protocol.Require(Scope==expected,"WRONG_PEER");
        Protocol.Require(Startup is {Library.Length:>0 and <=1024,EmergencyStop.Hotkey.Length:>0 and <=64} &&
            Path.IsPathFullyQualified(Startup.Library) && !Startup.Library.StartsWith(@"\\") &&
            !Startup.Library.Any(char.IsControl),"BROKER_CONFIG");
        StopKey.Parse(Startup.EmergencyStop.Hotkey);
        return Startup;
    }
}
