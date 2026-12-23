using System.Text.Json;
using CuaMux.Contracts;
using CuaMux.Manager;
using static CuaMux.Contracts.CommandKind;

namespace CuaMux.ManagerTests;

internal static partial class Suite
{
    private static void ApprovalCases()
    {
        Test("windowless pending request survives idle threshold and expires at original 120s", async () =>
        {
            await using var h = new Host();
            string id = Field(await h.Run(h.A,new(Request,Kind:ApprovalKind.Management)), "requestId");
            await h.Tick(60000);
            Check(!h.Manager.Exiting.IsCompleted && h.Worker.Generation == null);
            await h.Tick(60000);
            Code(await h.Run(h.A,new(Confirm,Id:id)),"REQUEST_CLOSED");
            Check(Data(await h.Run(h.A,new(Requests)))[0].GetProperty("state").GetString()=="expired");
            await h.Tick(60000);
            Check(h.Manager.Exiting.IsCompleted);
        });
        Test("review subscriptions, protected identity, self denial and first valid decision wins", async () =>
        {
            await using var h = new Host(new(){Requests=new(Management:ReviewMode.Reviewer)});
            h.Manager.SetAccess(h.A,Rights.Review);
            var waiting = h.Run(h.A,new(Requests,Wait:true));
            var q = new ClientCommand(Request,Kind:ApprovalKind.Management);
            var id = Field(await h.Run(h.B,q),"requestId");
            Check(Field(await h.Run(h.B,q),"requestId")==id);
            Check(Data(await waiting)[0].GetProperty("requestId").GetString()==id);
            Code(await h.Run(h.B,new(Review,Id:id)),"REVIEW_DENIED");
            Code(await h.Run(h.B,new(Confirm,Id:id)),"REVIEW_DENIED");
            var two = await System.Threading.Tasks.Task.WhenAll(
                System.Threading.Tasks.Task.Run(()=>h.Run(h.A,new(Review,Id:id))),
                System.Threading.Tasks.Task.Run(()=>h.Run(h.A,new(Review,Id:id,Deny:true))));
            Check(two.Count(x=>x.Reply.Ok)==1);
            await h.Tick(6000);
            Check(h.Events.Count==0 && h.Log.Events.Any(e=>e.Source=="Reviewer"));
        });
        Test("reviewer delay 5s, 10s aggregation, no repeat, focus suppression and dismissal", async () =>
        {
            await using var h = new Host(new(){Requests=new(Management:ReviewMode.Reviewer,ReviewerWaitSeconds:30)});
            h.Manager.SetAccess(h.A,Rights.Review);
            Data(await h.Run(h.B,new(Request,Kind:ApprovalKind.Management)));
            await h.Tick(4999);
            Check(h.Events.Count==0);
            await h.Tick(1);
            Check(h.Events.Single() == new Reminder(1,true,true,false,false));
            var c=h.Manager.Connect(new("other","default")).Caller;
            Data(await h.Run(c,new(Request,Kind:ApprovalKind.Management)));
            await h.Tick(9999);
            Check(h.Events.Count==1);
            await h.Tick(1);
            Check(h.Events.Count==2 && h.Events.Last().Count==2);
            await h.Tick(20000);
            Check(h.Events.Count==2);
            h.Manager.Panel(true,true);
            var d=h.Manager.Connect(new("third","default")).Caller;
            Data(await h.Run(d,new(Request,Kind:ApprovalKind.Management)));
            await h.Tick(6000);
            Check(h.Events.Count==2);
            await h.Tick(120000);
            Check(h.Events.Count==3 && h.Events.Last().Count==0);
        });
        Test("human reminder at 0, 2/4s coalesced, withdrawal at 7s, one count at 10s", async () =>
        {
            await using var h = new Host(new(){Requests=new(Management:ReviewMode.Dialog)});
            var request = new ClientCommand(Request,Kind:ApprovalKind.Management);
            var id=Field(await h.Run(h.A,request),"requestId");
            Code(await h.Run(h.A,new(Confirm,Id:id)),"REVIEW_DENIED");
            await h.Tick(2000);
            var cancelled=Field(await h.Run(h.B,request),"requestId");
            await h.Tick(2000);
            Data(await h.Run(h.A2,request));
            await h.Tick(3000);
            Data(await h.Run(h.B,new(Withdraw,Id:cancelled)));
            await h.Tick(3000);
            Check(h.Events.Select(x=>x.Count).SequenceEqual([1,2]));
        });
        Test("late approval after stop or deadline cannot activate", () =>
        {
            var registry = new Registry();
            var c = registry.Open(new("owner","context"),0).Caller;
            var book = new Approvals(registry,new Journal(), _=>{});
            var cfg = new Settings { Requests = new(Management:ReviewMode.Dialog) };
            var q = new ClientCommand(Request,Kind:ApprovalKind.Management);
            var t = book.Request(c,null,q,cfg,0);
            book.Decide(t.Id,null,ApprovalSource.User,false,1,true);
            book.Invalidate(2);
            Throws<ProtocolException>(()=>book.Activate(t,3),"REQUEST_CLOSED");
            var second = book.Request(c,null,q,cfg,5);
            book.Decide(second.Id,null,ApprovalSource.User,false,6,true);
            Throws<ProtocolException>(()=>book.Activate(second,120005),"REQUEST_CLOSED");
            Check(c.Actor.Access.Rights==Rights.None);
            return System.Threading.Tasks.Task.CompletedTask;
        });
        Test("grant defaults, policy reload, explicit duration, unavailable audit and emergency", async () =>
        {
            await using var h = new Host(new(){Requests=new(Elevation:ReviewMode.TwoStep)});
            Data(await h.Run(h.A,new(Acquire,"window")));
            var request = new ClientCommand(Request,Kind:ApprovalKind.Elevation);
            var before = Data(await h.Run(h.A,request));
            Check(before.GetProperty("durationSeconds").GetInt32()==300 && before.GetProperty("maxOperations").GetInt32()==10);
            h.Options = h.Options with { Elevation=new() { Grant=new(20,3) }, Requests=new() };
            Code(await h.Run(h.A,new(Reload)),"SETTING_DENIED");
            h.Options=h.Options with {Requests=new(Elevation:ReviewMode.TwoStep)};
            Data(await h.Run(h.A,new(Reload)));
            Check(Data(await h.Run(h.A,new(Requests)))[0].GetProperty("maxOperations").GetInt32()==10);
            Data(await h.Run(h.A,new(Withdraw,Id:before.GetProperty("requestId").GetString())));
            var after = Data(await h.Run(h.A,request with {DurationSeconds=45}));
            Check(after.GetProperty("durationSeconds").GetInt32()==45 && after.GetProperty("maxOperations").GetInt32()==3);
            Data(await h.Run(h.A,new(Confirm,Id:after.GetProperty("requestId").GetString())));
            Check(h.Log.Events.Any(x=>x.Source=="Caller"));
            h.Log.Healthy=false;
            Code(await h.Run(h.A,request),"ELEVATION_UNAVAILABLE");
            Data(await h.Run(h.A,new(Emergency)));
        });
    }

    private static void StorageCases()
    {
        Test("strict partial settings, invalid limits and unknown keys", () =>
        {
            var cfg = Wire.Decode<Settings>("""{"results":{"pageChars":4},"queue":{"ttlSeconds":2}}"""u8);
            cfg.Validate();
            Check(cfg.Results.MaxResults==8 && cfg.Queue.MaxTotal==128 && cfg.ChainSeconds==5);
            Throws<ProtocolException>(()=>Wire.Decode<Settings>("""{"driverPath":"invalid"}"""u8));
            Throws<ProtocolException>(()=>(cfg with {IdleSeconds=0}).Validate());
            return System.Threading.Tasks.Task.CompletedTask;
        });
        Test("unicode page slices, cross-page literals, per-page regex, LRU and expiry", () =>
        {
            var a = new Caller(new("a"),"one");
            var other = new Caller(a.Actor,"two");
            var cache=new Results();
            var cfg=new ResultSettings(4,2,10);
            string Save(string value)=>cache.Store(a,value,0,cfg).Data!.Value.GetProperty("resultId").GetString()!;
            var id=Save("A😀BC求值XYZ");
            JsonElement Read(ClientCommand q)=>cache.Reader(a,q,100,cfg)().Data!.Value;
            var get=new ClientCommand(Result,Id:id);
            Check(Read(get with {Page=2}).GetProperty("text").GetString()=="求值XY");
            Check(Read(get with {Page=2,Offset=1,Count=2}).GetProperty("text").GetString()=="值X");
            Check(Read(get with {Search="C求"}) .GetProperty("matches")[0].GetProperty("offset").GetInt32()==3);
            Check(Read(get with {Page=2,Search="^求.",Regex=true}).GetProperty("matches").GetArrayLength()==1);
            Throws<ProtocolException>(()=>Read(get with {Search="(",Regex=true}),"INVALID_REGEX");
            Throws<ProtocolException>(()=>cache.Reader(other,get,0,cfg),"RESULT_NOT_FOUND");
            var older=Save("discard"); Read(get); Save("new");
            Throws<ProtocolException>(()=>Read(get with {Id=older}),"RESULT_NOT_FOUND");
            Throws<ProtocolException>(()=>cache.Reader(a,get,10100,cfg),"RESULT_NOT_FOUND");
            return System.Threading.Tasks.Task.CompletedTask;
        });
        Test("simulated disk full blocks activation, keeps stop available and records an audit gap", async () =>
        {
            var dir=Path.Combine(AppContext.BaseDirectory,"Evidence",Protocol.NewId());
            int remaining=int.MaxValue;
            var audit = new FileAudit(dir,16384,32768,2,(name,mode) =>
            {
                if (--remaining < 0) throw new IOException("Test disk full", unchecked((int)0x80070070));
                return new FileStream(name,mode,FileAccess.Write,FileShare.Read);
            });
            var config = new Settings { Requests=new(Elevation:ReviewMode.TwoStep) };
            await using var manager = new Coordinator(new Fake(),config,audit);
            var a = manager.Connect(new("test-owner","main")).Caller;
            Data(await manager.CommandAsync(a,new(Acquire,"Editor")));
            var id = Field(await manager.CommandAsync(a,new(Request,Kind:ApprovalKind.Elevation)),"requestId");
            remaining = 1; // Allow Activating, then fail the Active write.
            Code(await manager.CommandAsync(a,new(Confirm,Id:id)),"ELEVATION_UNAVAILABLE");
            Check(!audit.Healthy);
            var pending=Data(await manager.CommandAsync(a,new(Requests)));
            Check(pending[0].GetProperty("state").GetString()=="cancelled");
            Data(await manager.CommandAsync(a,new(Emergency)));
            remaining = int.MaxValue;
            Data(await manager.CommandAsync(a,new(Status)));
            Check(audit.Healthy && Directory.GetFiles(dir).Any(f => File.ReadAllText(f).Contains("Gap")));
        });
        Test("journal file rotation, retention, unavailable directory and gap recovery", () =>
        {
            var dir=Path.Combine(AppContext.BaseDirectory,"Evidence",Protocol.NewId());
            var file=new FileAudit(dir,512,1536,2);
            long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            for (int i=0;i<60;i++) file.Write(new(now,"Test","OK"));
            var listing = new DirectoryInfo(dir).GetFiles("*.jsonl");
            Check(file.Healthy && listing.Length>1 && listing.Sum(x=>x.Length)<=1536);
            var locked = new FileAudit(Path.Combine(dir,"Locked"),new());
            locked.Write(new(now,"Test","Before"));
            using(var busy=File.Open(Directory.GetFiles(Path.Combine(dir,"Locked")).Single(),FileMode.Open,FileAccess.Read,FileShare.None))
            {
                locked.Write(new(now,"Test","Busy"));
                Check(!locked.Healthy);
            }
            locked.Write(new(now,"Test","After"));
            Check(locked.Healthy);
            file.Write(new(now+3*86400000L,"Test","NewDay"));
            Check(file.Healthy && Directory.GetFiles(dir).Length==1);
            var blocker=Path.Combine(dir,"Occupied");
            File.WriteAllText(blocker,"test");
            var broken=new FileAudit(blocker,new());
            broken.Write(new(now,"Test","Blocked"));
            Check(!broken.Healthy);
            File.Move(blocker,Path.Combine(dir,"Fixture.txt"));
            broken.Write(new(now,"Test","Recovered"));
            Check(broken.Healthy && File.ReadAllText(Directory.GetFiles(blocker).Single()).Contains("Gap"));
            return System.Threading.Tasks.Task.CompletedTask;
        });
    }
}
