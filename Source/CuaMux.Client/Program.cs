using System.Text;
using System.Text.Json;
using CuaMux.Contracts;
using CuaMux.Manager;
using CuaMux.Transport;

namespace CuaMux.Client;

internal sealed record Invocation(ClientOpen Identity, ClientCommand Command);
internal sealed record Output(ClientReply Reply, string? Instance = null, string? Credential = null, string? Base64 = null);

internal static class Program
{
    private static async Task<T> Call<T>(MessageStream pipe, RpcRequest request, CancellationToken ct) where T : IBody
    {
        await pipe.SendAsync(request, ct);
        var response = await pipe.ReceiveAsync<RpcResponse>(ct);
        Protocol.Require(response.Id == request.Id, "MISMATCHED_REPLY");
        if (response.Error != null)
        {
            response.Validate();
            Protocol.CheckId(response.Error.Message);
            throw new ProtocolException(response.Error.Message);
        }
        return response.Read<T>();
    }

    private static async Task<Output> Invoke(Invocation input)
    {
        var q = input.Command;
        input.Identity.Validate();
        q.Validate();
        bool launch = q.Action is CommandKind.Start or CommandKind.Windows or CommandKind.Acquire;
        var budget = new Deadline(q.TimeoutMs);
        var stream = Endpoint.Connect(launch,budget);
        if (stream == null) return new(q.Action is CommandKind.Status or CommandKind.Doctor ||
            q is {Action:CommandKind.Gui,Target:"status"}
            ? ClientReply.Done(new { online = false, running = false, simulated = true, managerReady = false, driverReady = false,
                executorReady = false, mockInstalled = File.Exists(Endpoint.Mock), new Settings().StartupSeconds })
            : ClientReply.Error("OFFLINE"));
        using var pipe = new MessageStream(stream);
        using var timeout = new CancellationTokenSource(budget.RemainingMs + 1500);
        var token = timeout.Token;
        var hello = new Hello(ChannelKind.Client, Protocol.ClientVersion);
        var peer = await Call<Welcome>(pipe, Wire.Request(Protocol.NewId(), "hello", hello), token);
        Protocol.Require(peer.Channel == ChannelKind.Client && peer.Version == Protocol.ClientVersion &&
            peer.Privilege == Privilege.Standard, "WRONG_PEER");
        var identity = input.Identity with { InspectOnly = input.Identity.Credential == null &&
            !q.Paged && (q.Action is CommandKind.Status or CommandKind.Doctor ||
                q is {Action:CommandKind.Gui,Target:"status"}) };
        var actor = await Call<ClientReady>(pipe, Wire.Request(Protocol.NewId(), "client.open", identity), token);
        Protocol.Require(budget.RemainingMs > 0, "DEADLINE_EXPIRED");
        var command = q with { ExpiresAtMs = budget.ExpiresAtMs };
        var reply = await Call<ClientReply>(pipe, Wire.Request(Protocol.NewId(), "client.command", command), token);
        var bytes = await pipe.ReceiveContentAsync(reply.Attachment, token);
        return new(reply, peer.Scope.InstanceId, actor.Credential, bytes.Length == 0 ? null : Convert.ToBase64String(bytes));
    }

    public static async Task<int> Main(string[] args)
    {
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        bool serving = args is ["--serve" or "--serve-window"];
        try
        {
            Endpoint.CheckHost();
            if (serving)
            {
                var startup = Settings.Load(Endpoint.Config);
                using var server = new Server();
                if (await server.RunAsync(startup, args[0] == "--serve-window"))
                    Endpoint.Restart(server, startup.StartupSeconds);
                return 0;
            }
            bool bridge = args is ["--stdio"] && Console.IsInputRedirected && Console.IsOutputRedirected;
            if (!bridge && args is not ["status" or "doctor"]) return 2;
            var input = bridge ? Wire.Decode<Invocation>(Encoding.UTF8.GetBytes(await Console.In.ReadLineAsync() ?? ""))
                : new Invocation(new("diagnostics", "default"), new(args[0] == "status" ? CommandKind.Status : CommandKind.Doctor));
            var output = await Invoke(input);
            Console.WriteLine(WireString(bridge ? output : output with { Credential = null }));
            return 0;
        }
        catch (Exception e)
        {
            if (serving) return 3;
            var code = e is ProtocolException ? e.Message : e is OperationCanceledException ? "TIMEOUT" : "CONNECTION_FAILED";
            Console.WriteLine(WireString(new(ClientReply.Error(code))));
            return 1;
        }
    }

    // The CLI envelope may contain a base64 attachment. It is not a JSON-RPC frame.
    private static string WireString(Output output) => JsonSerializer.Serialize(new
    {
        reply = Wire.Value(output.Reply), instance = output.Instance,
        credential = output.Credential, base64 = output.Base64
    });
}
