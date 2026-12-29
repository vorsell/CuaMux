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
    // Bring only the test fixture into view. Wait for a deliberate start click,
    // including when the OS grants foreground focus automatically.
    internal void PromptForTrial()
    {
        var work=Screen.PrimaryScreen!.WorkingArea;
        Location=new(work.Left+(work.Width-Width)/2,work.Top+(work.Height-Height)/2);
        TopMost=true;
        field.Hide();
        count.Bounds=new(30,40,430,54);
        count.Text=count.AccessibleName="开始前台测试";
        var prompt=new Label { Bounds=new(30,110,430,74),
            Text="请点击上方按钮，然后松开键鼠约 4 秒。\n仅在下方绿色区域测试两次滚轮和一次 Ctrl 拖动。\n关闭窗口即可取消等待。" };
        Controls.Add(prompt);
        count.Click+=(_,_)=>
        {
            prompt.Text="正在测试，请保持窗口在前台，等待自动关闭。";
            count.Text="测试中…";
        };
    }
    public static async Task<int> Measure(string library,string mode)
    {
        var tag=Guid.NewGuid().ToString("N");
        var exe=Path.Combine(AppContext.BaseDirectory,"CuaMux.ExecutorTests.exe");
        var file=Path.Combine(AppContext.BaseDirectory,tag+".json");
        bool front=mode is "foreground" or "extended-front";
        var flag=mode=="extended-front"?"--trial-front":front?"--foreground":"--fixture";
        using var fixture=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe,flag+" "+tag)
            { UseShellExecute=false,CreateNoWindow=true })!;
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
            int Read(string key)
            {
                using var source=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                using var json=System.Text.Json.JsonDocument.Parse(source);
                return json.RootElement.GetProperty(key).GetInt32();
            }
            if(front)
            {
                bool manual=mode=="extended-front";
                Console.WriteLine($"{(manual?"CLICK START":"FOCUS")} CuaMux-Check-{tag}");
                for(int n=0;n<600;n++)
                {
                    if(fixture.HasExited) throw new InvalidOperationException("Test cancelled before input");
                    if(manual?Read("clicks")>0:GetForegroundWindow()==handle) break;
                    await Task.Delay(100,deadline.Token);
                }
                if(manual && Read("clicks")==0) throw new TimeoutException("No start click in 60s, no input sent");
                if(GetForegroundWindow()!=handle) throw new TimeoutException("No focus, no input sent");
            }
            await Task.Delay(700);
            if(fixture.HasExited || (GetForegroundWindow()==handle)!=front)
                throw new InvalidOperationException("Fixture closed or focus changed before capture");
            await driver.InvokeAsync("get_window_state",new {pid=fixture.Id,window_id=(long)handle,
                include_screenshot=true,include_accessibility_tree=false},deadline.Token);
            if(mode is "extended-front" or "extended-back")
                return await WindowsTrialAdapter.MeasureAsync(driver,fixture,handle,front,Read,deadline.Token);
            var rect=System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
            foreach(var (tool,count) in new[]{("hover",0),("click",2),("click",1)})
            {
                if(!GetRect(handle,out var bounds)) throw new InvalidOperationException("Missing fixture");
                int x=Read("x")+(count==1?270:110), y=Read("y")+245;
                var point=new Point(bounds.Left+x,bounds.Top+y);
                if(fixture.HasExited || (GetForegroundWindow()==handle)!=front || !rect.Contains(point) ||
                    (front && GetAncestor(WindowFromPoint(point),2)!=handle))
                    throw new InvalidOperationException("Fixture focus or hit-test changed");
                var before=Cursor.Position;
                int startDown=Read("press"),startUp=Read("release"),startMoves=Read("Moves");
                var input=new Dictionary<string,object>{["pid"]=fixture.Id,["window_id"]=(long)handle,
                    ["x"]=x,["y"]=y,["delivery_mode"]=mode};
                if(count==1) input["modifier"]=new[]{"ctrl"};
                if(count==2) input["count"]=2;
                if(tool=="hover" && front)
                    input=new(){["x"]=point.X,["y"]=point.Y,["scope"]="desktop"};
                string result="returned";
                try { await driver.InvokeAsync(tool,input,deadline.Token); }
                catch(DriverError err) { result=err.Failure.ToString(); }
                await Task.Delay(700);
                Console.WriteLine($"{mode} {tool} count={count} {result} down={Read("press")-startDown} up={Read("release")-startUp} dbl={Read("Doubles")} ctrlKey={Read("CtrlKey")} ctrlFlag={Read("CtrlFlag")} moved={Cursor.Position!=before} hit={Cursor.Position==point} moves={Read("Moves")-startMoves} hover={Read("Hover")}");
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
