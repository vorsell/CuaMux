using CuaMux.Contracts;

namespace CuaMux.Driver;

internal static class DriverCapabilities
{
    // This describes dispatch capability. It cannot predict an application's response.
    internal static Capabilities Describe(IDriver tools,IWindowSystem system)
    {
        Support Available(ActionKind kind,string name) =>
            tools.Supports(name) ? system.SupportFor(kind) : Support.Unsupported;

        return new(Available(ActionKind.Click,"click"),Available(ActionKind.SetValue,"set_value"),
            Available(ActionKind.Capture,"get_window_state"),Support.Unsupported,Support.Unsupported);
    }

    internal static Failure? FailureFor(Support support)=>support switch
    {
        Support.Supported=>null,
        Support.Unsupported=>Failure.Unsupported,
        Support.PermissionRequired=>Failure.PermissionRequired,
        _=>Failure.CapabilityUnknown
    };
}
