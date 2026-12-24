using System.Threading.Channels;
using CuaMux.Contracts;
using CuaMux.CoreTests;
using CuaMux.Manager;
using CuaMux.Panel.Core;
using CuaMux.Platform;

static void Check(bool condition)
{
    if(!condition) throw new InvalidOperationException("Unexpected core behavior");
}

PermissionMatrixCases.Run();
Console.WriteLine("PASS permission columns, search, scoped moves, sticky labels and sidebar drafts");

var packs=LanguageCatalog.Parse([
    new("en",[new("en.json","""{"languageName":"English","message":"Step {0}","done":"Done"}""")]),
    new("fr",[new("fr.json","""{"languageName":"Français","message":"Pas {1}"}""")])
]);
Check(packs.Text("fr","message")=="Step {0}" && packs.Text("fr","missing")=="missing" &&
    packs.Name("fr")=="Français" && packs.Issues.Any(x=>x.Contains("invalid placeholders")));
Console.WriteLine("PASS language fallback from in-memory resources");

var draft=new SettingsDraft();
SettingInfo theme=new("gui.theme","general",SettingKind.Choice,SettingEffect.Live,"system","system","dark");
var startup=theme with {Key="gui.startup",Effect=SettingEffect.Restart};
draft.Read(new(7,[theme,startup],"",""));
draft.Set(theme,theme.Saved);
draft.Set(startup,"window");
Check(draft.Changes(false) is [{Key:"gui.theme"}] && draft.Changes(true) is [{Key:"gui.startup"}]);
Console.WriteLine("PASS saved and runtime edits use distinct baselines");

var request=new PanelTicket("id","actor","user","scope","test","Dialog","pending",9,200,60,3,3,
    [Ability.Read,Ability.Input]);
var cmd=PanelDecisions.Approve(request,15,1,[Ability.Read,Ability.Window]);
cmd.Validate();
Check(cmd is {Id:"id", Version:9, Seconds:15, Operations:1, Abilities:[Ability.Read]} &&
    PanelDecisions.Deny(request) is {Version:9,Action:PanelAction.Deny});
Check(PanelDecisions.Feedback("STALE_PANEL",s=>s)=="failed  ·  STALE_PANEL");
Console.WriteLine("PASS approval selection, ticket version and failed receipt");

var runtime=new PanelRuntime(true,false,false,false,false,false,false,
    "inactive","inactive",false,false,false,0,false,0,0,60,false,false,true,false);
PanelState frame=new(GuiMode.Window,1,"permissions",true,"en","light",new([],[request],[],runtime));
using(var connection=new TestPanel())
{
    bool ended=false;
    var seen=new TaskCompletionSource<PanelState>(TaskCreationOptions.RunContinuationsAsynchronously);
    var listening=connection.Listen(state=>seen.TrySetResult(state),()=>ended=true);
    connection.Frames.Writer.TryWrite(frame);
    Check(await seen.Task.WaitAsync(TimeSpan.FromSeconds(2))==frame);
    var first=connection.Command(cmd);
    var other=connection.Command(PanelDecisions.Deny(request));
    Check(connection.Sent.Count==2);
    connection.Replies.Writer.TryWrite(Wire.Success(Protocol.NewId(),new PanelReceipt("OK")));
    connection.Replies.Writer.TryWrite(Wire.Success(connection.Sent[1].Id,new PanelReceipt("STALE_PANEL")));
    Check(await other.WaitAsync(TimeSpan.FromSeconds(2))=="STALE_PANEL" && !first.IsCompleted);
    connection.Frames.Writer.Complete();
    await listening.WaitAsync(TimeSpan.FromSeconds(2));
    Check(ended && await first.WaitAsync(TimeSpan.FromSeconds(2))=="DISCONNECTED" &&
        await connection.Command(cmd)=="DISCONNECTED" && connection.Sent.Count==2);
}
Console.WriteLine("PASS in-memory panel feed and terminal disconnect");

var desktop=new TestDesktop();
using(var listeners=new StopListeners(new(true),(_,_)=>new Listener(),desktop))
{
    listeners.Start();
    string Coverage()=>Wire.Value(listeners.Describe(true)).GetProperty("coverage").GetString()!;
    Check(Coverage()=="secureDesktop" && desktop.Queries==0);
    desktop.Unlocked=true;
    Check(Coverage()=="unknown");
    desktop.Level=Privilege.Elevated;
    Check(Coverage()=="insufficient");
    desktop.Level=Privilege.Standard;
    Check(Coverage()=="sufficient");
}
Console.WriteLine("PASS inaccessible, unknown, elevated and ordinary foreground");
await DriverCases.Run();
ArchitectureCases.CheckDependencies();
Console.WriteLine("total=10 passed=10 failed=0");

internal sealed class TestPanel : PanelConnection
{
    public Channel<PanelState> Frames {get;}=Channel.CreateUnbounded<PanelState>();
    public Channel<RpcResponse> Replies {get;}=Channel.CreateUnbounded<RpcResponse>();
    public List<RpcRequest> Sent {get;}=[];
    protected override Task SendAsync(RpcRequest request,CancellationToken token)
    {
        Sent.Add(request);
        return Task.CompletedTask;
    }
    protected override Task<PanelState> ReceiveStateAsync(CancellationToken token) => Frames.Reader.ReadAsync(token).AsTask();
    protected override Task<RpcResponse> ReceiveReplyAsync(CancellationToken token) => Replies.Reader.ReadAsync(token).AsTask();
}
internal sealed class TestDesktop : IDesktopState
{
    public bool Unlocked;
    public int Queries;
    public Privilege Level=Privilege.Unknown;
    public bool InputAccessible()=>Unlocked;
    public int ForegroundPid(){Queries++;return 42;}
    public Privilege ForegroundPrivilege()=>Level;
}
internal sealed class Listener : IStopListener
{
    public bool Ready=>true;
    public string? Error=>null;
    public Task<bool> WaitForReleaseAsync(EmergencyStopSettings previous,EmergencyStopSettings next)=>Task.FromResult(true);
    public void Dispose() { }
}
