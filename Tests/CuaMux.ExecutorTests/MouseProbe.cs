using CuaMux.Driver;
using System.Runtime.InteropServices;
namespace CuaMux.ExecutorTests;

// Deliberately separate from the adapter. Probe only the test process' own client area.
internal sealed partial class CounterWindow
{
    private sealed class EventPanel : Panel
    {
        public int Doubles, Moves, CtrlFlag, CtrlKey, Hover;
        public EventPanel()
        {
            SetStyle(ControlStyles.StandardDoubleClick,true);
            MouseDoubleClick+=(_,_)=>Doubles++;
            MouseMove+=(_,_)=>Moves++;
            MouseHover+=(_,_)=>Hover++;
            MouseDown+=(_,_)=>CtrlKey+=ModifierKeys.HasFlag(Keys.Control)?1:0;
        }
        protected override void WndProc(ref Message m)
        {
            if(m.Msg==0x201 && ((long)m.WParam&8)!=0) CtrlFlag++;
            base.WndProc(ref m);
        }
    }
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point p);

    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window,uint flags);
    public static async Task<int> Measure(string library,string mode)
    {
        var tag=Guid.NewGuid().ToString("N");
        var exe=Path.Combine(AppContext.BaseDirectory,"CuaMux.ExecutorTests.exe");
        var file=Path.Combine(AppContext.BaseDirectory,tag+".json");
        bool front=mode=="foreground";
        var flag=front?"--foreground":"--fixture";
        using var fixture=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe,flag+" "+tag)
            { UseShellExecute=false })!;
        try
        {
            await using var session=WindowsDriver.Open(library);
            IDriver driver=session;
            for(int i=0;i<100 && !File.Exists(file);i++) await Task.Delay(100);
            await Task.Delay(500);
            fixture.Refresh();
            var handle=fixture.MainWindowHandle;
            if(handle==0 || fixture.MainWindowTitle!="CuaMux-Check-"+tag) throw new InvalidOperationException("Wrong fixture");
            using var deadline=new CancellationTokenSource(85000);
            await driver.InvokeAsync("list_windows",new {on_screen_only=false},deadline.Token);
            if(front) Console.WriteLine($"FOCUS CuaMux-Check-{tag}");
            for(int n=0;front && n<600 && GetForegroundWindow()!=handle;n++) await Task.Delay(100);
            int Read(string key)
            {
                using var json=System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
                return json.RootElement.GetProperty(key).GetInt32();
            }
            await Task.Delay(700);
            await driver.InvokeAsync("get_window_state",new {pid=fixture.Id,window_id=(long)handle,
                include_screenshot=true,include_accessibility_tree=false},deadline.Token);
            var rect=System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
            foreach(var tool in new[]{"move_cursor","double_click","click"})
            {
                if(!GetRect(handle,out var bounds)) throw new InvalidOperationException("Missing fixture");
                int x=Read("x")+(tool=="click"?270:110), y=Read("y")+245;
                var point=new Point(bounds.Left+x,bounds.Top+y);
                if(fixture.HasExited || (GetForegroundWindow()==handle)!=front || !rect.Contains(point) ||
                    (front && GetAncestor(WindowFromPoint(point),2)!=handle))
                    throw new InvalidOperationException("Fixture focus or hit-test changed");
                var before=Cursor.Position;
                int startDown=Read("press"),startUp=Read("release"),startMoves=Read("Moves");
                var input=new Dictionary<string,object>{["pid"]=fixture.Id,["window_id"]=(long)handle,
                    ["x"]=x,["y"]=y,["delivery_mode"]=mode};
                if(tool=="click") input["modifier"]=new[]{"ctrl"};
                if(tool=="move_cursor")
                {
                    input=new(){["x"]=point.X,["y"]=point.Y,["scope"]=front?"desktop":"window"};
                    if(!front) input["target"]=new {kind="window",pid=fixture.Id,window_id=(long)handle};
                }
                string result="returned";
                try { await driver.InvokeAsync(tool,input,deadline.Token); }
                catch(DriverError err) { result=err.Failure.ToString(); }
                await Task.Delay(700);
                Console.WriteLine($"{mode} {tool} {result} down={Read("press")-startDown} up={Read("release")-startUp} dbl={Read("Doubles")} ctrlKey={Read("CtrlKey")} ctrlFlag={Read("CtrlFlag")} moved={Cursor.Position!=before} hit={Cursor.Position==point} moves={Read("Moves")-startMoves} hover={Read("Hover")}");
            }
            return 0;
        }
        catch(Exception err) { Console.WriteLine(err.Message); return 1; }
        finally
        {
            if(!fixture.HasExited) { fixture.CloseMainWindow(); fixture.WaitForExit(2000); }
        }
    }
    [DllImport("user32.dll",EntryPoint="GetWindowRect")] private static extern bool GetRect(nint handle,out Rectangle rect);
}
