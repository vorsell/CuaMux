using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CuaMux.Contracts;

namespace CuaMux.ManagerTests;

internal static partial class Suite
{
    private sealed class Shell
    {
        private readonly string file;
        private readonly string owner;
        public string? Key;
        public string? Instance;
        public Shell(string path, string owner) => (file, this.owner) = (path, owner);

        public async Task<JsonElement> Call(ClientCommand command, string context = "main", string? error = null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            using var p = Process.Start(new ProcessStartInfo(file,"--stdio")
            {
                UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true, RedirectStandardOutput=true,
                StandardInputEncoding=new UTF8Encoding(false), StandardOutputEncoding=Encoding.UTF8
            })!;
            var input = new { identity = new ClientOpen(owner,context,Credential:Key), command };
            await p.StandardInput.WriteLineAsync(Encoding.UTF8.GetString(Wire.Encode(input)));
            p.StandardInput.Close();
            var output = await p.StandardOutput.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            Check(output.Length>0,"Missing CLI output "+p.ExitCode);
            using var document = JsonDocument.Parse(output);
            var env = document.RootElement;
            var reply = env.GetProperty("reply");
            var code = reply.GetProperty("code").GetString();
            Check(code==(error??"OK"),command.Action+" returned "+code);
            Key = env.GetProperty("credential").GetString() ?? Key;
            Instance = env.GetProperty("instance").GetString();
            if (command.Action == CommandKind.Shot && command.Queue)
                Check(env.GetProperty("base64").ValueKind == JsonValueKind.Null, "queue receipt included content");
            if (error == null && (command.Action == CommandKind.Shot && !command.Queue ||
                command.Action == CommandKind.Task && reply.GetProperty("data").TryGetProperty("steps",out _)))
            {
                var bytes = env.GetProperty("base64").GetBytesFromBase64();
                Check(bytes.Length==2*1024*1024+17 && bytes[^1]==(bytes.Length-1)%251);
            }
            return reply.TryGetProperty("data",out var data) ? data.Clone() : default;
        }
    }

    private static void ProcessCases()
    {
        Test("two independent CLI starters, one manager, lease resume, binary frame, cache and shutdown", async () =>
        {
            var here = new DirectoryInfo(AppContext.BaseDirectory);
            var bin = here.Parent!.Parent!;
            var root = Path.Combine(bin.Parent!.FullName,"ManagerTests",Protocol.NewId());
            // A separate install namespace ensures these tests never touch a user's running manager.
            string Stage(string program)
            {
                var dest = Path.Combine(root,"Results","bin",program,here.Name);
                Directory.CreateDirectory(dest);
                foreach (var source in Directory.GetFiles(Path.Combine(bin.FullName,program,here.Name)))
                    if (Path.GetExtension(source) is ".dll" or ".exe" or ".json")
                        File.Copy(source,Path.Combine(dest,Path.GetFileName(source)));
                return Path.Combine(dest,program+".exe");
            }
            Stage("CuaMux.MockExecutor");
            var exe = Stage("CuaMux.Client");
            Directory.CreateDirectory(Path.Combine(root,"Config"));
            File.WriteAllText(Path.Combine(root,"Config","Manager.local.json"),
                """{"idleSeconds":5,"results":{"pageChars":12},"sounds":{"enabled":false}}""");
            var a = new Shell(exe,"shared-label");
            var b = new Shell(exe,"shared-label");
            var offline = await a.Call(new(CommandKind.Status));
            Check(!offline.GetProperty("online").GetBoolean() && a.Key==null);
            Shell? controller = null;
            try
            {
                var starts = await Task.WhenAll(a.Call(new(CommandKind.Start)),b.Call(new(CommandKind.Start)));
                controller = starts[0].GetProperty("access").GetString()!.Contains("Runtime") ? a : b;
                Check(a.Instance!=null && a.Instance==b.Instance && a.Key!=b.Key);
                Check(starts.All(x=>!x.GetProperty("executorReady").GetBoolean()));
                var first = await a.Call(new(CommandKind.Acquire,"Editor"));
                var resumed = new Shell(exe,"shared-label"){Key=a.Key};
                var current = await resumed.Call(new(CommandKind.Heartbeat,LeaseSeconds:120));
                Check(first.GetProperty("session").GetString()==current.GetProperty("session").GetString());
                await b.Call(new(CommandKind.Info),error:"SESSION_EXPIRED");
                await b.Call(new(CommandKind.Acquire,"Editor"));
                await a.Call(new(CommandKind.Acquire,"Editor"),"aux");
                await a.Call(new(CommandKind.Click));
                await a.Call(new(CommandKind.Click),"aux");
                await b.Call(new(CommandKind.Tree),error:"CHAIN_BUSY");
                await b.Call(new(CommandKind.Shot));
                await b.Call(new(CommandKind.Shot));
                var pending = await b.Call(new(CommandKind.Shot,Queue:true));
                var queued = new ClientCommand(CommandKind.Task,Id:pending.GetProperty("taskId").GetString());
                for (int i=0;i<10;i++)
                {
                    var result = await b.Call(queued);
                    if (result.TryGetProperty("steps",out _)) break;
                    Check(i<9, "queued capture never completed");
                }
                var page=await a.Call(new(CommandKind.Windows,Paged:true));
                var id=page.GetProperty("resultId").GetString();
                await a.Call(new(CommandKind.Release));
                await a.Call(new(CommandKind.Release),"aux");
                await b.Call(new(CommandKind.Release));
                await controller.Call(new(CommandKind.Standby));
                var value=await resumed.Call(new(CommandKind.Result,Id:id,Page:2,Offset:1,Count:3));
                Check(value.GetProperty("count").GetInt32()==3);
                Check(!(await a.Call(new(CommandKind.Doctor))).GetProperty("executorReady").GetBoolean());
                var wake=await controller.Call(new(CommandKind.Wake));
                Check(wake.GetProperty("generation").GetString()!=first.GetProperty("generation").GetString());
            }
            finally
            {
                if (controller != null) await controller.Call(new(CommandKind.Stop));
                else
                {
                    // A failed startup may leave no credential. Restrict cleanup to this unique fixture.
                    foreach (var p in Process.GetProcessesByName("CuaMux.Client"))
                    {
                        using (p)
                        {
                            if (!p.HasExited && string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase))
                            {
                                p.Kill();
                                await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
                            }
                        }
                    }
                }
            }
            var observer=new Shell(exe,"observer");
            for(int i=0;i<20;i++)
            {
                await Task.Delay(100);
                if(!(await observer.Call(new(CommandKind.Status))).GetProperty("online").GetBoolean()) break;
            }
            Check(observer.Instance==null);
            var next = new Shell(exe,"shared-label");
            await next.Call(new(CommandKind.Start));
            try { await a.Call(new(CommandKind.Info),error:"STALE_CREDENTIAL"); }
            finally { await next.Call(new(CommandKind.Stop)); }
        });
    }
}
