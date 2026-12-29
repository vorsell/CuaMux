using CuaMux.Driver;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

internal static class SeatTest
{
    const string Lib="cuamux_xorg_test";
    const string Digest="76921C740796035FE4E383A3B5E915256EF3A7806ACE1754F7E78549EB9B08E7";
    [DllImport(Lib)] static extern nint seat_open();
    [DllImport(Lib)] static extern int seat_private_guard();
    [DllImport(Lib)] static extern int seat_target(nint display,uint xid,int pid);
    [DllImport(Lib)] static extern void seat_close(nint display);
    [DllImport(Lib)] static extern int seat_grab(nint display);
    [DllImport(Lib)] static extern int seat_poll(nint display);
    static void Check(bool ok,string message)
    {
        if(!ok) throw new InvalidOperationException(message);
    }
    static nint Connect()
    {
        var d=seat_open();
        Check(d!=0,"Active same-user Xorg on seat0 required");
        return d;
    }
    static nint Verified(string path)
    {
        using var f=File.OpenRead(path);
        Check(Convert.ToHexString(SHA256.HashData(f))==Digest,"Driver hash");
        return NativeLibrary.Load($"/proc/self/fd/{f.SafeFileHandle.DangerousGetHandle()}");
    }
    // No general-purpose target or tool argument. Only inspect the process created below.
    static async Task Read(string file,Process window,uint xid,nint d)
    {
        await using var session=new DriverSession(file,Verified);
        IDriver driver=session;
        using var timeout=new CancellationTokenSource(15000);
        var list=await driver.InvokeAsync("list_windows",new {on_screen_only=true},timeout.Token);
        Check(list["structuredContent"]?["windows"] is JsonArray rows &&
            rows.Any(w=>w?["pid"]?.ToString()==window.Id.ToString() &&
                        w?["window_id"]?.ToString()==xid.ToString()),"No matching PID + XID");
        Console.WriteLine("PASS Xorg XRes + Driver PID and XID");
        Check(!window.HasExited && seat_target(d,xid,window.Id)>0,"Target changed");
        var tree=await driver.InvokeAsync("get_window_state",new {
            pid=window.Id,window_id=xid,include_screenshot=false,include_accessibility_tree=true,
            tree_format="elements",max_elements=125
        },timeout.Token);
        var data=tree["structuredContent"];
        Check(new[]{"elements","observations"}.Any(key=>data?[key] is JsonArray nodes &&
            nodes.Any(node=>node?["label"]?.ToString()=="CuaMux Xorg Counter")),"GTK button not found");
        Console.WriteLine("PASS Driver returned the GTK button via AT-SPI, no screenshot");
    }

    static async Task Listen(Process window,uint xid,nint view,bool physical)
    {
        var listener=Connect();
        try
        {
            Check(seat_grab(listener)==1,"Ctrl+Shift+F10 already in use");
            var second=Connect();
            try { Check(seat_grab(second)==0,"Conflict not detected"); }
            finally { seat_close(second); }
            Console.WriteLine("PASS duplicate registration rejected");
            if(physical)
            {
                await window.StandardInput.WriteLineAsync("ready");
                Console.WriteLine("READY Ctrl+Shift+F10");
                long deadline=Environment.TickCount64+120000,releaseAt=0;
                int count=0;
                while(Environment.TickCount64<deadline)
                {
                    Check(!window.HasExited,"Target exited");
                    int state=seat_poll(listener);
                    Check(state>=0,"Lost X server");
                    if(state==1)
                    {
                        Check(seat_target(view,xid,window.Id)==2,"Expected fixture in foreground");
                        Check(++count==1,"Duplicate stop");
                    }
                    if(count==1 && state==0)
                    {
                        if(releaseAt==0) releaseAt=Environment.TickCount64;
                        if(Environment.TickCount64-releaseAt>=450) break;
                    }
                    await Task.Delay(8);
                }
                Check(count==1 && releaseAt>0,"No press and release before timeout");
                Console.WriteLine("PASS one trigger, focus and release");
            }
        }
        finally { seat_close(listener); }
        await Task.Delay(130);
        var after=Connect();
        try { Check(seat_grab(after)==1,"Grab still held"); }
        finally { seat_close(after); }
        Console.WriteLine("PASS reacquired and released hotkey");
    }

    static async Task<int> Main(string[] args)
    {
        if(!OperatingSystem.IsLinux() || args is not [var file,"--read" or "--conflict" or "--keys"] ||
            !Path.IsPathFullyQualified(file) || Environment.GetEnvironmentVariable("XDG_SESSION_TYPE")!="x11" ||
            Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")!="XFCE" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))) return 2;
        nint view=0;
        try
        {
            view=Connect();
            Check(seat_private_guard()==1,"Private Xvfb guard unexpectedly accepted Xorg");
            Console.WriteLine("PASS production private-display guard rejects Xorg");
            var start=new ProcessStartInfo("/usr/bin/python3")
                { UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true };
            start.ArgumentList.Add("-Bu");
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory,"Target.py"));
            using var window=Process.Start(start)!;
            try
            {
                var id=await window.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(9));
                Check(uint.TryParse(id,out uint xid) && xid!=0,"GTK XID");
                await Task.Delay(750);
                Check(!window.HasExited && seat_target(view,xid,window.Id)>0,"Unverified test window");
                await Read(file,window,xid,view);
                if(args[1]!="--read") await Listen(window,xid,view,args[1]=="--keys");
            }
            finally
            {
                window.StandardInput.Close();
                await window.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6));
            }
            Check(window.ExitCode==0 && string.IsNullOrEmpty(await window.StandardOutput.ReadToEndAsync()),
                "Target failed or F10 reached GTK");
            Console.WriteLine("PASS fixture closed, no F10 delivered");
            return 0;
        }
        catch(DriverError error) {Console.WriteLine("FAIL Driver "+error.Failure);return 1;}
        catch(Exception error) {Console.WriteLine("FAIL "+error.Message);return 1;}
        finally { if(view!=0) seat_close(view); }
    }
}
