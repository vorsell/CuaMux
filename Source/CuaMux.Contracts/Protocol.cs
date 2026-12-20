namespace CuaMux.Contracts;

// This is a local wire version, independent of the product and native ABI.
public enum ChannelKind { Client, Panel, Executor, Control }
public enum Privilege { Unknown, Standard, Elevated }
public enum Support { Unknown, Supported, Unsupported, PermissionRequired }

public sealed class ProtocolException(string code) : IOException(code);

public interface IBody
{
    void Validate();
}

public static class Protocol
{
    public const int MaxJson = 256 * 1024;
    public const int ChunkSize = 64 * 1024;
    public const int MaxAttachment = 4 * 1024 * 1024;
    public const int MaxInFlight = 8;
    public const int MaxSteps = 32;
    public const int MaxTimeoutMs = 300_000;

    public static ProtocolVersion ClientVersion { get; } = new(1, 0);
    public static ProtocolVersion InternalVersion { get; } = new(1, 0);

    public static ProtocolVersion VersionFor(ChannelKind channel) => channel switch
    {
        ChannelKind.Client or ChannelKind.Panel => ClientVersion,
        ChannelKind.Executor or ChannelKind.Control => InternalVersion,
        _ => throw new ProtocolException("INVALID_CHANNEL")
    };

    public static string NewId() => Guid.NewGuid().ToString("N");

    public static void Require(bool condition, string code = "INVALID_PARAMS")
    {
        if (!condition) throw new ProtocolException(code);
    }

    public static void CheckId(string? id)
    {
        Require(id is { Length: > 0 and <= 64 } &&
            id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'), "INVALID_ID");
    }

    public static long Sequence(string id)
    {
        CheckId(id);
        Require(long.TryParse(id, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var number)
            && number > 0 && id[0] != '0', "INVALID_SEQUENCE");
        return number;
    }
}

public sealed record ProtocolVersion(int Major, int Minor) : IBody
{
    public void Validate() => Protocol.Require(Major is > 0 and <= 65535 && Minor is >= 0 and <= 65535);
}

public sealed record Scope(string InstanceId, string Generation) : IBody
{
    public void Validate()
    {
        Protocol.CheckId(InstanceId);
        Protocol.CheckId(Generation);
    }
}

public sealed record Capabilities(Support BackgroundClick, Support SetValue,
    Support Capture, Support ListenHotkey, Support ConsumeHotkey);

public sealed record Hello(ChannelKind Channel, ProtocolVersion Version, Scope? Scope = null) : IBody
{
    public void Validate()
    {
        Version.Validate();
        Protocol.Require((Channel is ChannelKind.Executor or ChannelKind.Control) == (Scope != null));
        Scope?.Validate();
    }

    // The authenticated connection selects the role, never a field in the message.
    public ProtocolVersion Negotiate(ChannelKind boundChannel, Scope? expected)
    {
        Validate();
        Protocol.Require(Channel == boundChannel && Scope == expected, "WRONG_PEER");
        var local = Protocol.VersionFor(boundChannel);
        Protocol.Require(Version.Major == local.Major, "VERSION_CONFLICT");
        return new(local.Major, Math.Min(local.Minor, Version.Minor));
    }
}

public sealed record Welcome(ChannelKind Channel, ProtocolVersion Version, Scope Scope,
    Privilege Privilege, Capabilities Capabilities) : IBody
{
    public void Validate()
    {
        Scope.Validate();
        Version.Validate();
    }

    public void Match(Hello sent, Privilege expectedPrivilege)
    {
        Validate();
        Protocol.Require(Channel == sent.Channel && Scope == sent.Scope &&
            Version == sent.Negotiate(Channel, Scope) && Privilege == expectedPrivilege, "WRONG_PEER");
    }
}
