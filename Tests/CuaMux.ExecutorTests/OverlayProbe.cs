using System.Runtime.InteropServices;

namespace CuaMux.ExecutorTests;

internal sealed partial class InputProbe
{
    // Confine every hit test and pixel sample to a synthetic form. No desktop input.
    private sealed class Cover : Form
    {
        protected override bool ShowWithoutActivation=>true;
        public Cover(Point location)
        {
            ShowInTaskbar=false;
            FormBorderStyle=FormBorderStyle.None;
            StartPosition=FormStartPosition.Manual;
            Bounds=new(location,new Size(12,14));
            BackColor=Color.SlateGray;
        }
    }

    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd,int command);

    internal static int MeasureOverlay()
    {
        var active=GetForegroundWindow();
        var pointer=Cursor.Position;
        using var form=new InputProbe();
        using var adapter=new WindowsTrialAdapter(form);
        bool ok=false;
        form.Shown+=async (_,_) =>
        {
            try
            {
                Point local=new(160,60);
                if(!SetWindowPos(form.Handle,-1,0,0,0,0,0x53)) throw new InvalidOperationException("No test surface");
                await Task.Delay(400);
                if(form.Patch()!=0 || !adapter.Aim(local)) throw new InvalidOperationException("Test surface not clear");
                await Task.Delay(200);
                int before=form.Patch();
                bool through=WindowFromPoint(form.PointToScreen(new(166,70)))==form.Handle;
                form.Left-=112;
                await Task.Delay(400);
                int moved=form.Patch();
                Console.WriteLine($"visible={before} hitThrough={through} afterMove={moved}");
                if(!adapter.Aim(local)) throw new InvalidOperationException("Cannot re-aim");
                await Task.Delay(170);
                using(var cover=new Cover(form.PointToScreen(new(166,67))))
                {
                    cover.Show(form);
                    if(!SetWindowPos(cover.Handle,-1,0,0,0,0,0x53)) throw new InvalidOperationException("No cover");
                    await Task.Delay(380);
                    bool blocked=WindowFromPoint(form.PointToScreen(new(172,74)))==cover.Handle;
                    bool hidden=!adapter.MarkerVisible,denied=!adapter.Aim(local);
                    Console.WriteLine($"centerCovered={blocked} autoHidden={hidden} refusedCoveredAim={denied}");
                    ok=before>=60 && moved==before && through && blocked && hidden && denied;
                }
                await Task.Delay(150);
                if(!adapter.Aim(local)) throw new InvalidOperationException("Did not recover");
                await Task.Delay(150);
                bool restored=form.Patch()==before;
                using(var other=new InputProbe { Left=form.Left-form.Width-16 })
                using(var second=new WindowsTrialAdapter(other))
                {
                    if(!Screen.PrimaryScreen!.WorkingArea.Contains(other.Bounds))
                        throw new InvalidOperationException("Insufficient room for two test windows");
                    other.Show();
                    if(!SetWindowPos(other.Handle,-1,0,0,0,0,0x53)) throw new InvalidOperationException("Second surface unavailable");
                    await Task.Delay(250);
                    if(!second.Aim(local)) throw new InvalidOperationException("Second target covered");
                    await Task.Delay(220);
                    bool both=other.Patch()==before && form.Patch()==before;
                    adapter.Enabled=false;
                    await Task.Delay(180);
                    bool independent=form.Patch()==0 && other.Patch()==before;
                    adapter.Enabled=true;
                    if(!adapter.Aim(local)) throw new InvalidOperationException("Re-enable failed");
                    other.Close();
                    await Task.Delay(220);
                    bool isolated=!second.MarkerVisible && !second.Aim(local) && form.Patch()==before;
                    Console.WriteLine($"twoTargets={both} independentSwitch={independent} targetClosed={isolated} otherActivations={other.activations}");
                    ok &= both && independent && isolated && other.activations==0;
                }
                bool clipped=!adapter.Aim(new(form.ClientSize.Width-10,60)) && !adapter.MarkerVisible;
                if(!adapter.Aim(local)) throw new InvalidOperationException("Invalid ready state");
                await Task.Delay(150);
                ShowWindow(form.Handle,7); // SW_SHOWMINNOACTIVE
                await Task.Delay(410);
                bool minimized=form.WindowState==FormWindowState.Minimized;
                bool cleared=!adapter.MarkerVisible;
                bool refused=!adapter.Aim(local);
                Console.WriteLine($"afterCover={restored} edgeRejected={clipped} minimized={minimized} autoHidden={cleared} refusedMinimizedAim={refused}");
                ok &= restored && clipped && minimized && cleared && refused;
            }
            catch(Exception ex) { Console.WriteLine("FAIL "+ex.Message); ok=false; }
            finally { adapter.Dispose(); form.Close(); }
        };
        Application.Run(form);
        bool same=active==GetForegroundWindow();
        Console.WriteLine($"activations={form.activations} focusKept={same} pointerUnchanged={pointer==Cursor.Position}");
        return ok && same && form.activations==0 ? 0 : 1;
    }
}
