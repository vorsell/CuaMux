using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using CuaMux.Contracts;

namespace CuaMux.Driver;

internal sealed class DriverError(Failure failure, ScreenshotContextReason? reason=null, bool uncertain=false) : Exception
{
    public Failure Failure { get; } = failure;
    public ScreenshotContextReason? ScreenshotReason { get; } = reason;
    public bool Uncertain { get; } = uncertain ||
        failure is Failure.ExecutionFailed or Failure.Deadline or Failure.InvalidReply;
}

internal interface IDriver
{
    bool Supports(string name);
    Task<JsonObject> InvokeAsync(string name, object parameters, CancellationToken token);
}

public sealed class DriverSession : IDriver, IAsyncDisposable
{
    private readonly HashSet<string> tools;
    private nint handle;
    private static readonly string[] Exports = ["abi_version", "abi_is_compatible", "buffer_free",
        "create", "list_tools_json", "invoke", "shutdown", "operation_cancel", "operation_release", "destroy"];

    // Only one pinned library per executor process. Never search PATH or a working directory.
    internal DriverSession(string file, Func<string,nint> loadVerified)
    {
        nint lib=loadVerified(file);
        foreach (var name in Exports)
            Protocol.Require(NativeLibrary.TryGetExport(lib, "cua_driver_" + name + "_v1", out _), "DRIVER_SYMBOL");
        NativeLibrary.SetDllImportResolver(typeof(Native).Assembly,(name,_,_)=>name=="cua_driver_sdk"?lib:0);
        Protocol.Require(Native.cua_driver_abi_version_v1(out var v)==0 && v.Size==Marshal.SizeOf<Native.VersionInfo>() &&
            v.Major==1 && Native.cua_driver_abi_is_compatible_v1(1,1), "DRIVER_ABI");
        handle=Native.Open();
        try
        {
            tools=Inventory().Select(x=>x!["name"]!.ToString()).ToHashSet(StringComparer.Ordinal);
            Protocol.Require(Supports("list_windows") && Supports("get_window_state"), "DRIVER_TOOLS");
        }
        catch { Native.cua_driver_destroy_v1(ref handle); throw; }
    }
    internal JsonArray Inventory()
    {
        ObjectDisposedException.ThrowIf(handle==0,this);
        var raw=JsonNode.Parse(Native.List(handle))!;
        return raw as JsonArray ?? raw["tools"]!.AsArray();
    }
    public bool Supports(string name) => tools.Contains(name);
    async Task<JsonObject> IDriver.InvokeAsync(string name, object parameters, CancellationToken token)
    {
        if (!Supports(name)) throw new DriverError(Failure.Unsupported);
        var reply = await Native.Run(handle, name, JsonSerializer.Serialize(parameters), token);
        if (reply.Code == 5) throw new OperationCanceledException(token);
        if (reply.Code != 0) throw new DriverError(Failure.ExecutionFailed);
        var raw = JsonNode.Parse(reply.Raw)?.AsObject() ?? throw new DriverError(Failure.InvalidReply);
        CheckResult(raw);
        return raw;
    }

    internal static void CheckResult(JsonObject raw)
    {
        var data=raw["structuredContent"] as JsonObject;
        var refusal=data?["refusal"] as JsonObject;
        if(raw["isError"]?.GetValue<bool>()!=true && data?["refusal"]==null && data?["ok"]?.GetValue<bool>()!=false)
            return;

        var code=(data?["code"] ?? refusal?["code"])?.ToString();
        var effect=(data?["effect"] ?? refusal?["effect"])?.ToString();
        if(code=="screenshot_context_missing")
        {
            // Only an explicit refusal proves that the target received no input.
            if(effect!="refused") throw new DriverError(Failure.ExecutionFailed);
            var reason=(data?["reason"] ?? refusal?["reason"])?.ToString() switch
            {
                "window_never_read"=>ScreenshotContextReason.WindowNeverRead,
                "no_screenshot"=>ScreenshotContextReason.NoScreenshot,
                "window_resized"=>ScreenshotContextReason.WindowResized,
                "capture_failed"=>ScreenshotContextReason.CaptureFailed,
                "other_session"=>ScreenshotContextReason.OtherSession,
                "ambiguous_window"=>ScreenshotContextReason.AmbiguousWindow,
                _=>ScreenshotContextReason.Unspecified
            };
            throw new DriverError(Failure.ScreenshotContextMissing,reason);
        }
        // A provider can report background_unavailable after an earlier call with unknown effect.
        throw new DriverError(Classify(code ?? raw["content"]?[0]?["text"]?.ToString() ?? ""),
            uncertain:effect is "unverifiable" or "unknown");
    }

    internal static Failure Classify(string code)
    {
        var s = code.ToLowerInvariant();
        if (s.Contains("background_unavailable")) return Failure.BackgroundUnavailable;
        if (s.Contains("stale") || s.Contains("element_token")) return Failure.StaleReference;
        if (s.Contains("facility_unavailable") || s.Contains("unsupported") || s.Contains("not_supported")) return Failure.Unsupported;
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
