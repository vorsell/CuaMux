using System.Runtime.InteropServices;
using CuaMux.Panel;

namespace CuaMux.PanelTests.Ime;

internal sealed partial class ProbeWindow
{
    [DllImport("user32.dll",EntryPoint="SendMessageW")]
    private static extern nint SendMessage(nint target,uint message,nint flags,nint point);

    // Only address our own live controls. No SendInput, global mouse movement or keyboard input.
    private void ButtonMessage(ButtonBase button,bool down)
    {
        if(button.IsDisposed || !button.IsHandleCreated ||
           (button.FindForm()!=this && button.FindForm()?.Owner!=this))
            throw new InvalidOperationException("Invalid test target");
        int center=(button.ClientSize.Height/2<<16)|(button.ClientSize.Width/2);
        SendMessage(button.Handle,down?0x201u:0x202u,down?1:0,center);
    }

    private async void RunCases()
    {
        List<string> report=[];
        void Check(bool passed,string reason)
        {
            if(!passed) throw new InvalidOperationException(reason);
        }
        bool SameMode(InputTrace.State before)
        {
            log.Mark();
            var current=log.Current;
            return current.Layout==before.Layout &&
                (before.Ime.Open is not ("开" or "关") || current.Ime==before.Ime);
        }
        string State()
        {
            log.Mark();
            var s=log.Current;
            return $"{s.Focus} {s.Layout} {s.Ime}";
        }
        try
        {
            await Task.Delay(260);
            if(sample.TextLength==0)
            using(var bitmap=new Bitmap(Width,Height))
            {
                DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size));
                bitmap.Save(Path.Combine(log.Folder,"Window.png"),System.Drawing.Imaging.ImageFormat.Png);
            }
            // Exercise the real panel controls before the intentionally disabling A/F controls.
            foreach(string id in new[]{"B","C","D","D","D","E","E","A","F","G","H","H","H"})
            {
                if(IsDisposed) return;
                bool repeat=(id is "D" or "H" or "E") && clicks.ContainsKey(id);
                log.Mark(repeat?"连续点击":"自动对照",id);
                if(!repeat)
                {
                    sample.Focus();
                    await Task.Delay(120);
                    Check(sample.Focused,"input did not receive focus");
                }
                string before=State();
                var baseline=log.Current;
                var button=buttons[id];
                var previous=buttons["B"];
                int count=clicks.GetValueOrDefault(id);
                ButtonMessage(button,true);
                await Task.Delay(250);
                string pressed=State();
                Check(button.Focused,"button did not receive focus: "+id);
                bool preserve=button is PanelButton;
                bool held=SameMode(baseline);
                if(id=="E")
                {
                    // Run in the nested modal loop. Only close the dialog created for this case.
                    using var close=new System.Windows.Forms.Timer{Interval=160};
                    bool initial=false;
                    int phase=0;
                    close.Tick+=(_,_)=>
                    {
                        var target=count==0?cancel:confirm;
                        if(target==null) return;
                        held&=SameMode(baseline);
                        if(phase==0)
                        {
                            initial=cancel?.Focused==true;
                            phase++;
                            ButtonMessage(target,true);
                        }
                        else if(phase==1)
                        {
                            phase++;
                            ButtonMessage(target,false);
                        }
                        else
                        {
                            // A missing click must fail the case, not leave a blocking modal.
                            close.Stop();
                            target.FindForm()?.Close();
                        }
                    };
                    close.Start();
                    ButtonMessage(button,false);
                    Check(initial && phase==2 && reply==(count==0?DialogResult.Cancel:DialogResult.OK),"modal focus or reply");
                }
                else ButtonMessage(button,false);
                await Task.Delay(180);
                Check(clicks.GetValueOrDefault(id)==count+1,"missing click: "+id);
                Check(button.IsDisposed==(id is "C" or "D" or "H") && previous.IsDisposed==(id is "D" or "H"),"unexpected replacement");
                if(preserve) Check(held && SameMode(baseline),$"{id} changed IME: {before} -> {pressed} -> {State()}");
                report.Add($"PASS {id}{(id=="E"?"/"+reply:repeat?"/repeat":"")}   {before}   ->   {pressed}   ->   {State()}");
            }
            using var caption=new CaptionKey(d,"hide"){Name="CaptionKey"};
            using var toggle=new PanelCheckBox{Name="PanelCheckBox",Text="复选框"};
            foreach(ButtonBase control in new ButtonBase[]{caption,toggle})
            {
                control.SetBounds(history.Left,history.Top,d.U(96),d.U(30));
                log.Watch(control,control.Name);
                Controls.Add(control);
                control.BringToFront();
                sample.Focus();
                await Task.Delay(120);
                Check(sample.Focused,"input did not receive focus before "+control.Name);
                string before=State();
                var baseline=log.Current;
                ButtonMessage(control,true);
                await Task.Delay(120);
                string pressed=State();
                bool held=control.Focused && SameMode(baseline);
                ButtonMessage(control,false);
                await Task.Delay(120);
                Check(held && SameMode(baseline),$"{control.Name} focus or IME: {before} -> {pressed} -> {State()}");
                report.Add($"PASS {control.Name}   {before}   ->   {pressed}   ->   {State()}");
                control.Hide();
            }
            Check(toggle.Checked,"checkbox did not toggle");
            log.Mark("自动结束");
            result=0;
        }
        catch(Exception error) {report.Add($"FAIL {error.GetType().Name}: {error.Message}");}
        finally
        {
            File.WriteAllLines(Path.Combine(log.Folder,"Report.txt"),report);
            foreach(string line in report) Console.WriteLine(line);
            if(!IsDisposed) Close();
        }
    }
}
