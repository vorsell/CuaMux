using System.Net.Sockets;
using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.Platform.Linux;

// Per-launch private sockets. Accept both exact peers before giving either stream to the protocol.
public sealed class UnixChannels : IChildListener
{
    private readonly string childImage;
    private readonly Socket data;
    private readonly Socket control;
    public string Name { get; }

    public UnixChannels(string image)
    {
        childImage = image;
        Name = $"/run/user/{LinuxPeer.User}/cuamux-{Protocol.NewId()}";
        Directory.CreateDirectory(Name, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            data = LinuxPeer.Listen(new(Name + "/data"), 1);
            control = LinuxPeer.Listen(new(Name + "/control"), 1);
        }
        catch { Dispose(); throw; }
    }

    public async Task<ChannelPair> AcceptAsync(int childPid, CancellationToken token)
    {
        async Task<NetworkStream> Accept(Socket listener)
        {
            var client = await listener.AcceptAsync(token);
            try
            {
                LinuxPeer.Check(client, childImage, childPid);
                return new NetworkStream(client, ownsSocket: true);
            }
            catch { client.Dispose(); throw; }
        }

        try { return await Pair(Accept(data), () => Accept(control)); }
        finally { Dispose(); }
    }

    public static Privilege CurrentPrivilege()
    {
        LinuxPeer.RequireStandardUser();
        return Privilege.Standard;
    }

    public static async Task<ChannelPair> ConnectAsync(string name, int parentPid, CancellationToken token)
    {
        LinuxPeer.RequireStandardUser();
        string prefix = $"/run/user/{LinuxPeer.User}/cuamux-";
        Protocol.Require(name.StartsWith(prefix, StringComparison.Ordinal) &&
            name.Length == prefix.Length + 32 && name[prefix.Length..].All(char.IsAsciiHexDigit) &&
            parentPid > 1 && LinuxPeer.Parent == parentPid, "WRONG_PEER");

        async Task<NetworkStream> Connect(string channel)
        {
            var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await client.ConnectAsync(new UnixDomainSocketEndPoint(name + "/" + channel), token);
                LinuxPeer.Check(client, LinuxPeer.Sibling("CuaMux.Client"), parentPid);
                return new NetworkStream(client, ownsSocket: true);
            }
            catch { client.Dispose(); throw; }
        }
        return await Pair(Connect("data"), () => Connect("control"));
    }

    private static async Task<ChannelPair> Pair(Task<NetworkStream> start, Func<Task<NetworkStream>> second)
    {
        var first = await start;
        try { return new ChannelPair(first, await second()); }
        catch { first.Dispose(); throw; }
    }

    public void Dispose()
    {
        data?.Dispose();
        control?.Dispose();
        try { Directory.Delete(Name); }
        catch (IOException) { } // Never recursively delete an unexpected entry.
    }
}
