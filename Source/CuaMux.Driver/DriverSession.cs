using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Reflection.PortableExecutable;
using CuaMux.Contracts;

namespace CuaMux.Driver;

internal sealed class DriverError(Failure failure) : Exception
{
    public Failure Failure { get; } = failure;
}

internal interface IDriver
{
    bool Supports(string name);
    Task<JsonObject> InvokeAsync(string name, object parameters, CancellationToken token);
}

public sealed class DriverSession : IDriver, IAsyncDisposable
{
    private const string Hash = "8B00D7E43D37886DBA165BE7B16AC3D6038F3E7E3B29020340C61372D0C83AF7";
    private readonly HashSet<string> tools;
    private nint handle;
    private static readonly string[] Exports = ["abi_version", "abi_is_compatible", "buffer_free",
        "create", "list_tools_json", "invoke", "shutdown", "operation_cancel", "operation_release", "destroy"];

    // Only one pinned library per executor process. Never search PATH or a working directory.
    public DriverSession(string file)
    {
        Protocol.Require(Path.IsPathFullyQualified(file) && !file.StartsWith(@"\\") && File.Exists(file), "DRIVER_MISSING");
        using var source = File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        using (var pe = new PEReader(source, PEStreamOptions.LeaveOpen))
            Protocol.Require(pe.PEHeaders.CoffHeader.Machine == Machine.Amd64 && RuntimeInformation.ProcessArchitecture == Architecture.X64,
                "DRIVER_ARCH");
        source.Position = 0;
        Protocol.Require(Convert.ToHexString(SHA256.HashData(source)) == Hash, "DRIVER_HASH");
        nint lib = NativeLibrary.Load(Path.GetFullPath(file), typeof(Native).Assembly,
            DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32);
        foreach (var name in Exports)
            Protocol.Require(NativeLibrary.TryGetExport(lib, "cua_driver_" + name + "_v1", out _), "DRIVER_SYMBOL");
        NativeLibrary.SetDllImportResolver(typeof(Native).Assembly,(name,_,_)=>name=="cua_driver_sdk"?lib:0);
        Protocol.Require(Native.cua_driver_abi_version_v1(out var v)==0 && v.Size==Marshal.SizeOf<Native.VersionInfo>() &&
            v.Major==1 && Native.cua_driver_abi_is_compatible_v1(1,1), "DRIVER_ABI");
        handle=Native.Open();
        try
        {
            var raw=JsonNode.Parse(Native.List(handle))!;
            var items=raw as JsonArray ?? raw["tools"]!.AsArray();
            tools=items.Select(x=>x!["name"]!.ToString()).ToHashSet(StringComparer.Ordinal);
            Protocol.Require(Supports("list_windows") && Supports("get_window_state"), "DRIVER_TOOLS");
        }
        catch { Native.cua_driver_destroy_v1(ref handle); throw; }
    }
    public bool Supports(string name) => tools.Contains(name);
    async Task<JsonObject> IDriver.InvokeAsync(string name, object parameters, CancellationToken token)
    {
        if (!Supports(name)) throw new DriverError(Failure.Unsupported);
        var reply = await Native.Run(handle, name, JsonSerializer.Serialize(parameters), token);
        if (reply.Code == 5) throw new OperationCanceledException(token);
        if (reply.Code != 0) throw new DriverError(Failure.ExecutionFailed);
        var raw = JsonNode.Parse(reply.Raw)?.AsObject() ?? throw new DriverError(Failure.InvalidReply);
        var data = raw["structuredContent"] as JsonObject;
        if (raw["isError"]?.GetValue<bool>() == true || data?["refusal"] != null || data?["ok"]?.GetValue<bool>() == false)
        {
            var code = (data?["code"] ?? data?["refusal"]?["code"] ?? raw["content"]?[0]?["text"])?.ToString() ?? "";
            throw new DriverError(Classify(code));
        }
        return raw;
    }

    internal static Failure Classify(string code)
    {
        var s = code.ToLowerInvariant();
        if (s.Contains("background_unavailable")) return Failure.BackgroundUnavailable;
        if (s.Contains("stale") || s.Contains("element_token")) return Failure.StaleReference;
        if (s.Contains("unsupported") || s.Contains("not_supported")) return Failure.Unsupported;
        if (s.Contains("permission") || s.Contains("access_denied")) return Failure.PermissionRequired;
        if (s.Contains("timeout")) return Failure.Deadline;
        return Failure.ExecutionFailed;
    }

    public async ValueTask DisposeAsync()
    {
        if (handle == 0) return;
        try { await Native.Run(handle,null,"",CancellationToken.None); }
        finally { Native.cua_driver_destroy_v1(ref handle); }
    }
}
