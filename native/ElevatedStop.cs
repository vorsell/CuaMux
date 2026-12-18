using System;
using System.IO;
using System.Threading;

// The controller may arm a single stop chord once per approved host.
// No executable path, key events, TC command or per-session grant crosses here.
internal sealed class ElevatedStop : IDisposable
{
    readonly CancellationTokenSource end = new CancellationTokenSource();
    readonly TextWriter output;
    readonly string identity;
    Thread worker;

    internal ElevatedStop(TextWriter output, int pid, int rid)
    {
        this.output = output;
        identity = " " + pid + " " + rid;
    }

    internal bool Handle(string request)
    {
        if (request == "HOTKEY OFF") {
            end.Cancel();
            return true;
        }
        if (worker != null && request.StartsWith("HOTKEY CHECK ", StringComparison.Ordinal)) {
            uint id;
            if (request.Length > 23 || !uint.TryParse(request.Substring(13), out id)) return false;
            output.WriteLine("HOTKEY LEVEL " + id + " " + ElevationHost.ForegroundLevel());
            return true;
        }
        if (worker != null || end.IsCancellationRequested || request.Length > 21 ||
            !request.StartsWith("HOTKEY START ", StringComparison.Ordinal)) return false;
        string[] chord = request.Substring(13).Split(' ');
        worker = new Thread(() => {
            string result;
            try {
                result = StopHotkey.Run(chord, message => {
                    if (message == "READY") output.WriteLine("HOTKEY READY" + identity);
                    if (message == "STOP") output.WriteLine("HOTKEY STOP");
                }, end.Token);
            } catch { result = "UNAVAILABLE"; }
            // Terminal signals follow unhook and release of the chord claim.
            try { output.WriteLine("HOTKEY " + result); } catch (IOException) {}
            catch (ObjectDisposedException) {}
        }) { IsBackground = true };
        try {
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        } catch { output.WriteLine("HOTKEY UNAVAILABLE"); }
        return true;
    }

    public void Dispose()
    {
        end.Cancel();
        if (worker != null && worker.IsAlive) worker.Join(1000);
        if (worker == null || !worker.IsAlive) end.Dispose();
    }
}
