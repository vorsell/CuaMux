using System.Text;
using System.Text.Json.Nodes;
using CuaMux.Contracts;

namespace CuaMux.ProtocolTests;

internal static partial class Suite
{
    private static byte[] Example(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Examples", name + ".json"));
    private static RpcRequest Request(string name) => Wire.Decode<RpcRequest>(Example(name));
    private static RpcResponse Response(string name) => Wire.Decode<RpcResponse>(Example(name));

    private static void ContractCases()
    {
        Test("global grants, custom scopes and page-only guidance retain explicit nulls", () =>
        {
            foreach(string? scope in new string?[]{null,"bound"})
            {
                var item=new GrantedItem("Read","observe",scope,100);
                var actor=new PanelActor("actor","test",["Read"],1,100,false,Items:[item]);
                var copy=DesktopPayload.Decode<PanelActor>(DesktopPayload.Encode(actor));
                Check(copy.Items?.Single()==item);
                var grant=new GroupGrant(null,[new("observe",scope,5)]);
                var command=new PanelCommand(PanelAction.Grant,"actor",0,Selection:grant,GroupVersion:1);
                var rpc=Wire.Request("grant","panel.action",command);
                var received=Wire.Decode<RpcRequest>(Wire.Encode(rpc));
                Check(received.Bind(ChannelKind.Panel) is PanelCommand {Selection:{Profile:null} choice} &&
                    choice.Scopes.SequenceEqual(grant.Scopes));
                Throws<ProtocolException>(()=>received.Bind(ChannelKind.Client));
            }
            var guide=new PanelGuide("guide","permissions",null);
            Check(DesktopPayload.Decode<PanelGuide>(DesktopPayload.Encode(guide))==guide);
            Throws<ProtocolException>(()=>Wire.Decode<GrantedItem>(
                """{"key":"Read","group":"observe","until":100}"""u8),"INVALID_JSON");
            return Task.CompletedTask;
        });

        Test("panel preferences accept language tags and grant adjustments preserve only unchanged scopes", () =>
        {
            var preference=new PanelCommand(PanelAction.Preferences,Language:"fr-CA",Theme:"system");
            var wire=Wire.Request("locale","panel.action",preference);
            Check(Wire.Decode<RpcRequest>(Wire.Encode(wire)).Bind(ChannelKind.Panel) is PanelCommand {Language:"fr-CA"});
            Throws<ProtocolException>(()=>wire.Bind(ChannelKind.Client));
            foreach(string tag in new[]{"","../en","fr_CA","fr--CA","en.json"})
                Throws<ProtocolException>(()=>(preference with {Language=tag}).Validate());

            var keep=new GroupScope("observe",Keep:true);
            var grant=new GroupGrant(null,[keep,new("edit",Seconds:30)],Adjust:true);
            var change=new PanelCommand(PanelAction.Grant,"actor",2,Selection:grant,GroupVersion:4);
            var edit=Wire.Request("adjust","panel.action",change);
            Check(Wire.Decode<RpcRequest>(Wire.Encode(edit)).Bind(ChannelKind.Panel) is
                PanelCommand {Selection:{Adjust:true} choice} && choice.Scopes.SequenceEqual(grant.Scopes));
            Throws<ProtocolException>(()=>edit.Bind(ChannelKind.Client));
            Throws<ProtocolException>(()=>(change with {Selection=grant with {Adjust=false}}).Validate());
            foreach(var bad in new[]{keep with {Seconds=1},keep with {Session="other"}})
                Throws<ProtocolException>(()=>(change with {Selection=grant with {Scopes=[bad]}}).Validate());
            return Task.CompletedTask;
        });

        Test("only the panel channel accepts scoped user decisions", () =>
        {
            var notice=new PanelNotice(7,3);
            Check(Wire.Decode<PanelNotice>(Wire.Encode(notice))==notice);
            var request=Request("PanelAction");
            Check(request.Bind(ChannelKind.Panel) is PanelCommand {Action:PanelAction.Deny,Version:2});
            Throws<ProtocolException>(()=>request.Bind(ChannelKind.Client));
            Throws<ProtocolException>(()=>request.Bind(ChannelKind.Executor));
            Throws<ProtocolException>(()=>new PanelCommand(PanelAction.Grant,"id",2,Rights:["Root"]).Validate());
            var preview=Wire.Request("sound","panel.action",new PanelCommand(PanelAction.PreviewSound,"warning"));
            Check(preview.Bind(ChannelKind.Panel) is PanelCommand {Action:PanelAction.PreviewSound});
            Throws<ProtocolException>(()=>preview.Bind(ChannelKind.Client));
            Throws<ProtocolException>(()=>new PanelCommand(PanelAction.PreviewSound,"other").Validate(),"INVALID_CUE");
            Throws<ProtocolException>(()=>new PanelCommand(PanelAction.Recover).Validate());
            var edit=new PanelCommand(PanelAction.ApplySettings,Version:1,Changes:[new("idleSeconds","120")]);
            var config=Wire.Request(Protocol.NewId(),"panel.action",edit);
            Check(config.Bind(ChannelKind.Panel) is PanelCommand {Action:PanelAction.ApplySettings});
            Throws<ProtocolException>(()=>config.Bind(ChannelKind.Client));
            Throws<ProtocolException>(()=>(edit with {Changes=[new("a","b"),new("a","c")]}).Validate());
            Throws<ProtocolException>(()=>(edit with {Action=PanelAction.Presence}).Validate());
            Throws<ProtocolException>(()=>new PanelCommand(PanelAction.RestartManager).Validate());
            foreach(var action in new[]{PanelAction.RestartPanel,PanelAction.RestartManager})
            {
                var restart=Wire.Request(Protocol.NewId(),"panel.action",new PanelCommand(action,Epoch:1));
                Check(restart.Bind(ChannelKind.Panel) is PanelCommand cmd && cmd.Action==action);
                Throws<ProtocolException>(()=>restart.Bind(ChannelKind.Client));
            }
            Throws<ProtocolException>(()=>new ClientCommand(CommandKind.Gui,"restartManager").Validate());
            Throws<ProtocolException>(()=>new ClientCommand(CommandKind.Gui,"approve").Validate());
            Throws<ProtocolException>(()=>new ClientCommand(CommandKind.Status,Gui:GuiMode.Tray).Validate());
            return Task.CompletedTask;
        });

        Test("receipt mapping includes both the inset and the crop in physical window pixels",()=>
        {
            var frame=new FrameInfo("f",100,40,new(20,10,201,90),new(-1900,10,1920,1080),144,new(8,1,1904,1071));
            var mapping=Wire.Value(FrameGeometry.ToWindow(frame)!);
            Check(mapping.GetProperty("offsetX").GetInt32()==28 && mapping.GetProperty("offsetY").GetInt32()==11);
            Check(mapping.GetProperty("scaleX").GetDouble()==2.01 && mapping.GetProperty("scaleY").GetDouble()==2.25);
            Check(frame.Map(0,0)==(29,12) && frame.Map(99,39)==(227,99));
            Check(FrameGeometry.ToWindow(frame with {ImageBounds=new(0,0,0,0)})==null);
            Check(FrameGeometry.ToWindow(frame with {Source=new(1800,2,160,20)})==null);
            return Task.CompletedTask;
        });

        Test("scoped native operations reject a missing reference or mixed coordinate spaces", () =>
        {
            var frame=(ClientCommand)Request("ClientFrame").Bind(ChannelKind.Client);
            Check(frame.Steps is [{ Frame:"frame-id", X:42, Y:28 }]);
            var op=(Execute)Request("DesktopStep").Bind(ChannelKind.Executor);
            var control=op.Steps.Single().Operation!;
            Check(control.Element=="node-id" && control.Snapshot=="tree-id" && control.Writes);
            Throws<ProtocolException>(()=>(control with { Snapshot=null }).Validate());
            Throws<ProtocolException>(()=>(control with { Frame="f", X=1, Y=2 }).Validate());
            Throws<ProtocolException>(()=>Request("DesktopStep").Bind(ChannelKind.Client));
            return Task.CompletedTask;
        });

        Test("permit control is internal, closed, single step and cannot request a DLL", () =>
        {
            var permit=(Execute)Request("Authorize").Bind(ChannelKind.Executor);
            Check(permit.Steps[0].Permit?.Abilities is [Ability.Read]);
            Throws<ProtocolException>(()=>Request("Authorize").Bind(ChannelKind.Client));
            Throws<ProtocolException>(()=>Request("Authorize").Bind(ChannelKind.Control));
            Throws<ProtocolException>(()=>(permit with {Steps=[..permit.Steps,..permit.Steps]}).Validate());
            Throws<ProtocolException>(()=>(permit.Steps[0] with {Grant=null}).Validate());
            Throws<ProtocolException>(()=>new ClientCommand(CommandKind.Request,Kind:ApprovalKind.Elevation,
                Abilities:[Ability.Read,Ability.Read]).Validate());
            var raw=Encoding.UTF8.GetString(Example("Authorize")).Replace("\"actor\":", "\"library\":\"x\",\"actor\":");
            Throws<ProtocolException>(()=>Wire.Decode<RpcRequest>(Encoding.UTF8.GetBytes(raw)).Bind(ChannelKind.Executor));
            return Task.CompletedTask;
        });

        Test("client command examples bind batches, single-use approvals and stop plans only on client channels",()=>
        {
            foreach(string name in new[]{"ClientBatch","ClientStopPlan","ClientApprovedClose"})
            {
                var request=Request(name);
                var command=(ClientCommand)request.Bind(ChannelKind.Client);
                command.Validate();
                Throws<ProtocolException>(()=>request.Bind(ChannelKind.Executor));
            }
            return Task.CompletedTask;
        });

        Test("versioned wire examples round-trip without CLR metadata", () =>
        {
            var hello = (Hello)Request("Hello").Bind(ChannelKind.Executor, handshake: true);
            var welcome = Response("Welcome").Read<Welcome>();
            welcome.Match(hello, Privilege.Standard);
            Check(welcome.Capabilities.SetValue == Support.PermissionRequired);
            Check(welcome.Capabilities.ListenHotkey == Support.Unknown);
            Check(welcome.Capabilities.ConsumeHotkey == Support.Unsupported);
            Check(Request("ClientClick").Bind(ChannelKind.Client) is ClientClick);
            var execute = (Execute)Request("Execute").Bind(ChannelKind.Executor);
            var result = Response("Result").Read<ExecutionResult>();
            result.Match(execute);
            Check(result.Steps[0].Effect == null);
            Check(Request("Cancel").Bind(ChannelKind.Control) is Control { Action: ControlKind.Cancel });
            Check(Request("Stop").Bind(ChannelKind.Control) is Control { Action: ControlKind.Stop });
            Check(Response("Stopped").Read<Ack>().StopEpoch == 1);
            Throws<ProtocolException>(() => Response("Conflict").Read<Welcome>(), "VERSION_CONFLICT");
            Check(JsonNode.DeepEquals(JsonNode.Parse(Example("Execute")),
                JsonNode.Parse(Wire.Encode(Wire.Request("1", "execute", execute)))));
            Check(JsonNode.DeepEquals(JsonNode.Parse(Example("Result")),
                JsonNode.Parse(Wire.Encode(Wire.Success("1", result)))));
            return Task.CompletedTask;
        });

        Test("broker signals cannot be replayed as RPC or forged by attaching a client source",()=>
        {
            var signal=Wire.Decode<StopSignal>(Example("StopSignal"));
            var receipt=new StopSignal(signal.Scope,true,Receipt:Protocol.NewId());
            Check(Wire.Decode<StopSignal>(Wire.Encode(receipt))==receipt);
            Check(signal.Ready && signal.Press is { Tick:5000,ForegroundPid:42 });
            Check(JsonNode.DeepEquals(JsonNode.Parse(Example("StopSignal")),JsonNode.Parse(Wire.Encode(signal))));
            Throws<ProtocolException>(()=>Request("StopSignal").Bind(ChannelKind.Client));
            var emergency=Request("ClientEmergency");
            Check(emergency.Bind(ChannelKind.Client) is ClientCommand { Action:CommandKind.Emergency });
            Throws<ProtocolException>(()=>emergency.Bind(ChannelKind.Control));
            var forged=emergency with { Params=Wire.Value(new { action="emergency",source="panel" }) };
            Throws<ProtocolException>(()=>forged.Bind(ChannelKind.Client));
            return Task.CompletedTask;
        });

        Test("manager commands are client-only and validate budgets, field names and roles", () =>
        {
            Check(Request("ClientOpen").Bind(ChannelKind.Client) is ClientOpen { Credential: null });
            Check(Request("ClientCommand").Bind(ChannelKind.Client) is ClientCommand
                { Action: CommandKind.Acquire, LeaseSeconds: 120 });
            Throws<ProtocolException>(() => Request("ClientCommand").Bind(ChannelKind.Panel));
            Throws<ProtocolException>(() => Request("ClientOpen").Bind(ChannelKind.Control));
            Throws<ProtocolException>(() => new ClientCommand(CommandKind.Run, Steps: []).Validate());
            Throws<ProtocolException>(() => new ClientCommand(CommandKind.Stop, AfterSeconds: 1, Cancel: true).Validate());
            Throws<ProtocolException>(() => new ClientOpen("a", "../profile").Validate());
            var raw = Encoding.UTF8.GetString(Example("ClientCommand")).Replace("\"Editor\"", "\"Editor\",\"admin\":true");
            Throws<ProtocolException>(() => Wire.Decode<RpcRequest>(Encoding.UTF8.GetBytes(raw)).Bind(ChannelKind.Client));
            return Task.CompletedTask;
        });

        Test("control metadata selectors are bounded find filters, not input or invocation arguments",()=>
        {
            var find=new ClientCommand(CommandKind.Find,AutomationId:"RunButton",Actions:["invoke","toggle"],
                Field:"actions",Search:"^inv",Regex:true);
            var wire=Wire.Request("ax","client.command",find);
            Check(Wire.Decode<RpcRequest>(Wire.Encode(wire)).Bind(ChannelKind.Client)
                is ClientCommand {AutomationId:"RunButton",Actions:["invoke","toggle"],Field:"actions"});
            Throws<ProtocolException>(()=>new ClientCommand(CommandKind.Tree,AutomationId:"x").Validate());
            Throws<ProtocolException>(()=>new ClientCommand(CommandKind.Run,Actions:["toggle"],
                Steps:[new(ActionKind.Press,Key:"f8")]).Validate());
            Throws<ProtocolException>(()=>(find with {Actions=[]}).Validate());
            Throws<ProtocolException>(()=>(find with {Actions=["bad action"]}).Validate());
            Throws<ProtocolException>(()=>(find with {Actions=Enumerable.Repeat("invoke",33).ToArray()}).Validate());
            Throws<ProtocolException>(()=>(find with {AutomationId=new string('x',513)}).Validate());
            Throws<ProtocolException>(()=>(find with {Field="token"}).Validate());
            Throws<ProtocolException>(()=>new ClientCommand(CommandKind.Find,Field:"automationId").Validate());
            Throws<ProtocolException>(()=>new ClientCommand(CommandKind.Element,Element:"e",Field:"actions").Validate());
            return Task.CompletedTask;
        });

        Test("window selectors, input preconditions and conditional reads have distinct contracts",()=>
        {
            new ClientCommand(CommandKind.WaitWindow,Title:"Editor",ProcessId:10,IntervalMs:100).Validate();
            new ClientCommand(CommandKind.Find,ExactName:"A",States:["enabled","focused"],Interactive:true).Validate();
            new ClientCommand(CommandKind.Element,Element:"e",Field:"value",Count:2).Validate();
            new ClientStep(ActionKind.Press,Key:"f5",WaitForFocus:true,WaitForPointerInside:true).Validate();
            foreach(var kind in new[]{ActionKind.WaitChange,ActionKind.WaitStable,ActionKind.WaitFocus,ActionKind.WaitPointerInside})
            {
                var wait=new ClientStep(kind,IntervalMs:100);
                wait.Validate();
                Check(!wait.Writes && Permission.Required(kind)==Ability.Read);
                var req=new Execute(SampleScope,1,new("w",SampleScope.Generation),
                    [new(StepKind.Desktop,Operation:wait)],1000,Environment.TickCount64+1000);
                var result=ExecutionResult.Interrupted(req,Failure.Cancelled,true);
                result.Match(req);
                Check(result.Steps[0].ReadSubmitted && result.Steps[0].Dispatch==Dispatch.NotSent);
            }
            Throws<ProtocolException>(()=>new ClientCommand(CommandKind.WaitWindow).Validate());
            Throws<ProtocolException>(()=>new ClientCommand(CommandKind.Tree,Id:"old").Validate());
            Throws<ProtocolException>(()=>new ClientCommand(CommandKind.History,ExactName:"x").Validate());
            Throws<ProtocolException>(()=>new ClientCommand(CommandKind.Element,Field:"name").Validate());
            Throws<ProtocolException>(()=>new ClientStep(ActionKind.WaitChange,Samples:3).Validate());
            Throws<ProtocolException>(()=>new ClientStep(ActionKind.WaitStable,Samples:1).Validate());
            Throws<ProtocolException>(()=>new ClientStep(ActionKind.WaitFocus,IntervalMs:0).Validate());
            Throws<ProtocolException>(()=>new ClientStep(ActionKind.Activate,WaitForFocus:true).Validate());
            Throws<ProtocolException>(()=>new ClientStep(ActionKind.WaitStable,Region:[1,1,0,1]).Validate());
            return Task.CompletedTask;
        });
        Test("minor downgrade and handshake binding", () =>
        {
            var hello = new Hello(ChannelKind.Executor, new(1, 99), SampleScope);
            Check(hello.Negotiate(ChannelKind.Executor, SampleScope) == Protocol.InternalVersion);
            Throws<ProtocolException>(() => hello.Negotiate(ChannelKind.Control, SampleScope));
            Throws<ProtocolException>(() => hello.Negotiate(ChannelKind.Executor, new("other", "worker")));
            Throws<ProtocolException>(() => new Hello(ChannelKind.Client, new(1, 0), SampleScope).Validate());
            var peer = Response("Welcome").Read<Welcome>();
            Throws<ProtocolException>(() => peer.Match((Hello)Request("Hello").Bind(ChannelKind.Executor, true),
                Privilege.Elevated));
            return Task.CompletedTask;
        });

        Test("separate client, panel, executor and control method lists", () =>
        {
            var panel = Wire.Request("q", "panel.status", new PanelStatus());
            Check(panel.Bind(ChannelKind.Panel) is PanelStatus);
            Throws<ProtocolException>(() => panel.Bind(ChannelKind.Client));
            Throws<ProtocolException>(() => Request("ClientClick").Bind(ChannelKind.Executor));
            Throws<ProtocolException>(() => Request("Cancel").Bind(ChannelKind.Executor));
            Throws<ProtocolException>(() => Request("Execute").Bind(ChannelKind.Client));
            Throws<ProtocolException>(() => Request("Execute").Bind(ChannelKind.Panel));
            Throws<ProtocolException>(() => Request("Execute").Bind(ChannelKind.Control));
            Throws<ProtocolException>(() => Request("Execute").Bind(ChannelKind.Executor, true));
            Throws<ProtocolException>(() => (Request("Execute") with { Method = "driver.call" }).Bind(ChannelKind.Executor));
            return Task.CompletedTask;
        });

        Test("strict JSON, duplicate keys, missing fields, raw handles, enum aliases and type injection", () =>
        {
            string raw = Encoding.UTF8.GetString(Example("Execute"));
            foreach (string invalid in new[]
            {
                "null", "[]", "{", raw + "{}", raw.Replace("\"id\":", "\"id\":\"bad\",\"id\":"),
                raw.Replace("\"1\"", "1"), raw.Replace("\"stopEpoch\": 0,", ""),
                raw.Replace("\"stopEpoch\": 0,", "\"stopEpoch\": 1,\"stopEpoch\": 0,"),
                raw.Replace("\"click\"", "1"), raw.Replace("\"click\"", "\"Click\""),
                raw.Replace("\"click\"", "\"click, wait\""), raw.Replace("\"click\"", "\"driver.raw\""),
                raw.Replace("\"windowId\":", "\"hwnd\":42,\"windowId\":"),
                raw.Replace("\"windowId\":", "\"$type\":\"Object\",\"windowId\":"),
                raw.Replace("\"windowId\":", "\"privilege\":\"elevated\",\"windowId\":"),
                raw.Replace("\"steps\": [", "\"steps\": [null,"),
                raw.Replace("\"steps\": [", "\"steps\": [{\"action\":\"wait\",\"delayMs\":0},"),
                raw.Replace("\"remainingMs\": 2800", "\"remainingMs\": 0"),
                raw.Replace("\"remainingMs\": 2800", "\"remainingMs\": 300001")
            })
            {
                Check(invalid != raw);
                Throws<ProtocolException>(() => Wire.Decode<RpcRequest>(Encoding.UTF8.GetBytes(invalid))
                    .Bind(ChannelKind.Executor));
            }
            var client = Encoding.UTF8.GetString(Example("ClientClick")).Replace("\"sessionId\":", "\"pid\":4,\"sessionId\":");
            Throws<ProtocolException>(() => Wire.Decode<RpcRequest>(Encoding.UTF8.GetBytes(client)).Bind(ChannelKind.Client));
            return Task.CompletedTask;
        });

        Test("results require evidence, step correspondence and unambiguous envelopes", () =>
        {
            var result = Response("Result").Read<ExecutionResult>();
            var verified = result.Steps[0] with { Effect = Effect.Verified };
            Throws<ProtocolException>(verified.Validate);
            (verified with { Evidence = Evidence.TargetEvent }).Validate();
            Throws<ProtocolException>(() => (result with { Steps = [result.Steps[1]] }).Validate());
            Throws<ProtocolException>(() => (Response("Result") with { Error = new(-1, "BAD") }).Validate());
            Throws<ProtocolException>(() => new RpcResponse("2.0", "empty").Validate());
            Throws<ProtocolException>(() => (result with { Attachment = new("a", "image/png", 123) })
                .Match((Execute)Request("Execute").Bind(ChannelKind.Executor)));
            Throws<ProtocolException>(() => (SampleExecute() with { Steps = new Step[Protocol.MaxSteps + 1] }).Validate());
            return Task.CompletedTask;
        });
    }
}
