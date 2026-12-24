using System.Diagnostics;
using System.Text.Json.Nodes;
using CuaMux.Driver;

namespace CuaMux.ExecutorTests;

// Explicit live diagnostic. Read only this form, with no input, screenshots or Manager sessions.
// Keep raw tokens, control text and native snapshot IDs out of the report.
internal sealed class SinceProbe : Form
{
    private readonly Button run=new() {Name="RunButton",Text="Run",AccessibleName="Run",Bounds=new(16,14,144,34)};
    private readonly CheckBox option=new() {Name="Option",Text="Option",Checked=true,Bounds=new(16,56,144,32)};
    private readonly Button inserted=new() {Name="First",Text="First",Bounds=new(16,96,144,34)};
    private int activations;
    protected override bool ShowWithoutActivation=>true;

    public static int Fixture()
    {
        if(!Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
        using var form=new SinceProbe();
        form.Shown+=async (_,_) =>
        {
            Console.WriteLine(form.Handle.ToInt64());
            while(await Task.Run(Console.ReadLine) is {} step)
            {
                switch(step)
                {
                    case "rename":
                        form.run.Text=form.run.AccessibleName="Pause";
                        form.option.Checked=false;
                        break;
                    case "insert":
                        form.Controls.Add(form.inserted);
                        form.Controls.SetChildIndex(form.inserted,0);
                        break;
                    case "toggle": form.option.Checked=!form.option.Checked; break;
                    default: form.Close(); return;
                }
                Console.WriteLine("ready");
            }
            form.Close();
        };
        Application.Run(form);
        return form.activations==0 ? 0 : 1;
    }

    public static async Task<int> Measure(string library)
    {
        // As with normal execution, the UIA provider lives outside the process reading it.
        var path=Path.Combine(AppContext.BaseDirectory,"CuaMux.ExecutorTests.exe");
        using var child=Process.Start(new ProcessStartInfo(path,"--since-fixture")
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true
        })!;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            var reply=await child.StandardOutput.ReadLineAsync(timeout.Token);
            if(!long.TryParse(reply,out long handle) || handle<=0 || child.HasExited)
                throw new InvalidOperationException("Test window unavailable");
            async Task Step(string command)
            {
                await child.StandardInput.WriteLineAsync(command);
                if(await child.StandardOutput.ReadLineAsync(timeout.Token)!="ready")
                    throw new InvalidOperationException("Fixture did not acknowledge the change");
            }
            await ReadAsync(library,child.Id,handle,Step,timeout.Token);
        }
        catch(DriverError ex) { Console.WriteLine("FAIL Driver "+ex.Failure); return 1; }
        catch(Exception ex) { Console.WriteLine("FAIL "+ex.Message); return 1; }
        finally
        {
            child.StandardInput.Close();
            if(!child.WaitForExit(5000)) throw new TimeoutException("Fixture still running");
        }
        if(child.ExitCode!=0) { Console.WriteLine("FAIL fixture exit or foreground activation"); return 1; }
        Console.WriteLine("PASS diagnostic completed, activations=0");
        return 0;
    }

    private SinceProbe()
    {
        Text="CuaMux AXTree check";
        ShowInTaskbar=true;
        StartPosition=FormStartPosition.Manual;
        ClientSize=new(260,145);
        var area=Screen.PrimaryScreen!.WorkingArea;
        Location=new(area.Right-Width-32,area.Bottom-Height-48);
        Controls.AddRange([run,option]);
        Activated+=(_,_)=>activations++;
    }

    private static async Task ReadAsync(string library,int pid,long window,Func<string,Task> step,CancellationToken cancel)
    {
        await using var session=WindowsDriver.Open(library);
        IDriver driver=session;
        int readNumber=0;
        async Task<JsonObject> Read(string? since=null,int limit=2500)
        {
            var args=new Dictionary<string,object> {
                ["pid"]=pid,["window_id"]=window,["tree_format"]="elements",["max_elements"]=limit,
                ["include_screenshot"]=false,["include_accessibility_tree"]=true
            };
            if(since!=null) args["since"]=since;
            readNumber++;
            JsonObject raw;
            try { raw=await driver.InvokeAsync("get_window_state",args,cancel); }
            catch(DriverError e)
            {
                Console.WriteLine($"Read {readNumber} since={since!=null} limit={limit} failure={e.Failure}");
                throw;
            }
            var data=raw["structuredContent"]!.AsObject();
            if(data["pid"]?.ToString()!=pid.ToString() || data["window_id"]?.ToString()!=window.ToString())
                throw new InvalidOperationException("Unexpected window");
            return data;
        }
        static string Id(JsonObject data)=>data["snapshot_id"]!.ToString();
        static JsonObject Row(JsonObject data,string id)=>data["elements"]!.AsArray().OfType<JsonObject>()
            .Single(n=>n["automation_id"]?.ToString()==id);
        static void Report(string step,JsonObject data)
        {
            var reindexed=data["tree_diff"]?.ToString().Contains("reindexed",StringComparison.OrdinalIgnoreCase);
            Console.WriteLine($"{step} since_status={data["since_status"]} rows={data["elements"]?.AsArray().Count} "+
                $"counts={data["diff_counts"]?.ToJsonString()} complete={data["elements_complete"]} "+
                $"truncated={data["truncated"]} reindexed={reindexed}");
        }

        static void Require(bool ok,string description)
        {
            if(!ok) throw new InvalidOperationException(description);
        }
        static void CheckDiff(string step,JsonObject data,string expected,int added,int changed)
        {
            Report(step,data);
            var counts=data["diff_counts"];
            Require(data["since_status"]?.ToString()==expected &&
                counts?["added"]?.GetValue<int>()==added && counts["changed"]?.GetValue<int>()==changed &&
                counts["removed"]?.GetValue<int>()==0 && data["elements"]?.AsArray().Count==added+changed,
                "Unexpected delta for "+step);
        }
        async Task CheckScope(string step,string reference,string status,int limit=2500)
        {
            var data=await Read(reference,limit);
            Report(step,data);
            Require(data["since_status"]?.ToString()==status && data["diff_counts"]==null &&
                data["truncated"]?.GetValue<bool>()==(limit==1),"Unexpected fallback for "+step);
            if(limit!=1) _=Row(data,"RunButton");
        }

        var first=await Read();
        var unchanged=await Read(Id(first));
        CheckDiff("unchanged",unchanged,"no_change",0,0);
        await step("rename");
        var changed=await Read(Id(unchanged));
        CheckDiff("rename+toggle",changed,"diff",0,2);
        var before=await Read();
        if(Row(before,"RunButton")["label"]?.ToString()!="Pause" ||
            Row(before,"Option")["selected"]?.GetValue<bool>()!=false)
            throw new InvalidOperationException("Test change not visible");
        await step("insert");
        var delta=await Read(Id(before));
        CheckDiff("insert",delta,"diff",1,0);
        var after=await Read();
        var oldIndex=Row(before,"RunButton")["element_index"]!.ToString();
        var newIndex=Row(after,"RunButton")["element_index"]!.ToString();
        bool rotated=Row(before,"RunButton")["element_token"]?.ToString()!=Row(after,"RunButton")["element_token"]?.ToString();
        Console.WriteLine($"full verification: index={oldIndex}->{newIndex} tokenChanged={rotated} inserted={Row(after,"First")!=null}");
        Require(oldIndex!=newIndex && rotated && delta["tree_diff"]?.ToString()
            .Contains("reindexed",StringComparison.OrdinalIgnoreCase)==true,"Missing reindex evidence");
        await CheckScope("smaller scope",Id(after),"view_changed",1);
        var narrow=await Read(limit:1);
        await CheckScope("larger scope",Id(narrow),"view_changed");
        await CheckScope("unknown","sffffffff","unknown_snapshot");

        // Distinguish a real retained reference lost under pressure from a made-up ID.
        var baseline=await Read();
        int reads=0;
        foreach(int target in new[]{1,4,16,64})
        {
            while(reads<target)
            {
                await step("toggle");
                await Read();
                reads++;
            }
            var aged=await Read(Id(baseline));
            Report($"retention after {reads} newer reads",aged);
            reads++;
            var status=aged["since_status"]?.ToString();
            if(status=="unknown_snapshot")
            {
                Require(aged["elements_complete"]?.GetValue<bool>()==true && aged["diff_counts"]==null,
                    "Expected a full capture for the evicted baseline");
                _=Row(aged,"RunButton");
                return;
            }
            Require(status is "diff" or "no_change","Unexpected retention response");
        }
        Console.WriteLine("LIMIT baseline retained through the bounded read count, eviction unverified");
    }
}
