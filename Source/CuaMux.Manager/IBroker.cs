using CuaMux.Platform;
using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.Manager;

public interface IBroker : IAsyncDisposable
{
    string? Generation { get; }
    Task StartAsync(CancellationToken token);
    Task<Reply> SendAsync(string generation,string window,Step step,Deadline budget,CancellationToken token);
    Task HaltAsync(bool resume);
    Task CloseAsync();
}

public interface IBrokerStopControl
{
    Task ChangeStopAsync(EmergencyStopSettings settings);
}
