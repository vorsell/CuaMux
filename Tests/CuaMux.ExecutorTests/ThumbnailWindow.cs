using System.Runtime.InteropServices;
using System.Text.Json;

namespace CuaMux.ExecutorTests;

// A passive target. All coordinates come from this window, independently of Driver metadata.
internal sealed class ThumbnailWindow : Form
{
    private readonly string path;
    private readonly Rectangle screen=Screen.PrimaryScreen!.Bounds;
    private readonly Point[] targets;
    private readonly System.Windows.Forms.Timer timeout=new(){Interval=180000};
    private Point down,up;
    private int presses,releases,activations;

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint h,nint after,int x,int y,int width,int height,uint flags);
    protected override bool ShowWithoutActivation=>true;

    public ThumbnailWindow(string tag)
    {
        path=Path.Combine(AppContext.BaseDirectory,tag+".json");
        Text="CuaMux-Check-"+tag;
        AutoScaleMode=AutoScaleMode.None;
        FormBorderStyle=FormBorderStyle.None;
        StartPosition=FormStartPosition.Manual;
        Bounds=screen;
        DoubleBuffered=true;
        targets=(from row in new[]{1,3,5} from col in new[]{1,3,5}
                 select new Point(screen.Width*col/6,screen.Height*row/6)).ToArray();
        // Paint the background and targets as one immutable bitmap. A capture
        // between background erase and individual marks would have no usable target.
        var board=new Bitmap(screen.Width,screen.Height,System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using(var g=Graphics.FromImage(board))
        using(var ink=new SolidBrush(Color.FromArgb(10,225,190)))
        {
            g.Clear(Color.FromArgb(20,33,53));
            foreach(var p in targets) g.FillRectangle(ink,p.X-18,p.Y-18,37,37);
            TextRenderer.DrawText(g,"CuaMux  /  Thumbnail accuracy",Font,new Point(18,16),Color.White);
        }
        BackgroundImageLayout=ImageLayout.None;
        BackgroundImage=board;
        Activated+=(_,_)=>activations++;
        Shown+=(_,_)=>{
            // HWND_BOTTOM, SWP_NOACTIVATE. Do not cover the user's working windows.
            if(!SetWindowPos(Handle,1,screen.X,screen.Y,screen.Width,screen.Height,0x0010)) { Close();return; }
            Refresh();
            Record();
        };
        MouseDown+=(_,e)=>{ if(e.Button==MouseButtons.Left) { down=e.Location;presses++; } };
        MouseUp+=(_,e)=>{ if(e.Button==MouseButtons.Left) { up=e.Location;releases++;Record(); } };
        timeout.Tick+=(_,_)=>Close();
        Disposed+=(_,_)=>{timeout.Dispose();board.Dispose();};
        timeout.Start();
    }

    private void Record()
    {
        var data=new {primary=screen==Screen.PrimaryScreen!.Bounds && Bounds==screen &&
            RectangleToScreen(ClientRectangle)==screen,Left,Top,Width,Height,DeviceDpi,
            targets,presses,releases,down,up,activations};
        File.WriteAllText(path+".tmp",JsonSerializer.Serialize(data));
        File.Move(path+".tmp",path,true);
    }
}
