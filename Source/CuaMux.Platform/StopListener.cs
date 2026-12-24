using CuaMux.Contracts;

namespace CuaMux.Platform;

public sealed record EmergencyStopSettings(bool Enabled=false,string Hotkey="Ctrl+F10",bool Consume=true,
    bool FollowElevation=true,bool RequireManualResume=true);

public interface IStopListener : IDisposable
{
    bool Ready { get; }
    string? Error { get; }
    Task<bool> WaitForReleaseAsync(EmergencyStopSettings previous, EmergencyStopSettings next);
}
