namespace CuaMux.Transport;

// Reject a connection until all of its channels are bound to the expected child.
public interface IChildListener : IDisposable
{
    string Name { get; }
    Task<ChannelPair> AcceptAsync(int childPid, CancellationToken token);
}
