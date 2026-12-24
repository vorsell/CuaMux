using System.ComponentModel;
using System.Runtime.InteropServices;
using CuaMux.Contracts;

namespace CuaMux.Panel;

internal sealed partial class MainWindow
{
    private bool compactRail;
    private Action arrangeHeader=null!;
    private int Rail=>compactRail?72:Labels.Language=="zh"?164:180;
    private const int TopHeight=82;
    private const int MinimizeCommand=0xF020,MaximizeCommand=0xF030,RestoreCommand=0xF120,CloseCommand=0xF060;
    private const int HitMax=9;
    private bool customCaption,maxPressed,maxTracking;

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseTracking
    {
        public int Size,Flags;
        public nint Window;
        public int HoverTime;
    }
    [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref MouseTracking tracking);
    private CaptionKey? maximizeKey;
    private CaptionPanel? topBar;
    private CaptionText hotkeyLabel=null!,hotkeyStatus=null!;
    private readonly ToolTip hints=new(){ShowAlways=true};

    [DllImport("user32.dll")] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd,int msg,nint wParam,nint lParam);
    private void SystemCommand(int command)=>PostMessageW(Handle,0x112,command,0);

    private void ConfigureCaption()
    {
        CancelMaxPress();
        maxTracking=false;
        maximizeKey=null;
        topBar=null;
        bool enabled=!SystemInformation.HighContrast && OperatingSystem.IsWindowsVersionAtLeast(10);
        if(enabled==customCaption) return;
        customCaption=enabled;
        const int frameChanged=0x20,noMoveSizeOrActivation=0x17;
        SetWindowPos(Handle,0,0,0,0,0,frameChanged|noMoveSizeOrActivation);
    }

    // Extend only the top of the client area. Keep the native sizing borders, system
    // commands, window placement and shell behavior, including negative monitor origins.
    protected override void WndProc(ref Message m)
    {
        const int calculate=0x83,hitTest=0x84;
        if(!customCaption){base.WndProc(ref m);return;}
        if(m.Msg==calculate && m.WParam!=0)
        {
            int left=Marshal.ReadInt32(m.LParam),top=Marshal.ReadInt32(m.LParam,4);
            base.WndProc(ref m);
            int inset=IsZoomed(m.HWnd)?Math.Max(0,Marshal.ReadInt32(m.LParam)-left):0;
            Marshal.WriteInt32(m.LParam,4,top+inset);
            m.Result=0;
            return;
        }
        if(m.Msg==hitTest && d!=null)
        {
            var at=PointToClient(MessagePoint(m));
            if(ClientRectangle.Contains(at) && at.Y<d.U(TopHeight))
            {
                if(!IsZoomed(m.HWnd) && at.Y<d.U(6))
                    m.Result=at.X<d.U(8)?13:at.X>=ClientSize.Width-d.U(8)?14:12;
                else if(OverMax(at)) m.Result=HitMax; // Keep Windows 11 Snap Layouts.
                else m.Result=topBar?.GetChildAtPoint(at) is Button?1:2;
                return;
            }
        }
        if(HandleMaxMouse(ref m)) return;
        base.WndProc(ref m);
    }

    // NC messages use signed screen coordinates, captured client messages use client coordinates.
    private static Point MessagePoint(Message m)=>new(unchecked((short)m.LParam),unchecked((short)(m.LParam>>16)));
    private bool OverMax(Point at)=>maximizeKey is {IsDisposed:false,Visible:true} key && key.Bounds.Contains(at);
    private void ToggleMaximize()=>SystemCommand(IsZoomed(Handle)?RestoreCommand:MaximizeCommand);
    private void CancelMaxPress()
    {
        if(!maxPressed) return;
        maxPressed=false;
        if(maximizeKey is {IsDisposed:false} key) key.Hot=false;
        if(Capture) Capture=false;
    }

    // DefWindowProc tracks and paints a second button at the stock caption position.
    // Keep the shell hit test, but handle the custom button's press/release ourselves.
    private bool HandleMaxMouse(ref Message m)
    {
        const int ncMove=0xA0,ncDown=0xA1,ncUp=0xA2,ncDouble=0xA3,ncLeave=0x2A2;
        const int move=0x200,up=0x202,cancel=0x1F,captureChanged=0x215;
        if(maximizeKey is not {IsDisposed:false} key) return false;
        switch(m.Msg)
        {
            case ncMove when m.WParam==HitMax:
                if(!maxTracking)
                {
                    var tracking=new MouseTracking {Size=Marshal.SizeOf<MouseTracking>(),Flags=0x12,Window=m.HWnd};
                    maxTracking=TrackMouseEvent(ref tracking); // TME_NONCLIENT | TME_LEAVE
                }
                key.Hot=true;
                return true;
            case ncMove:
                key.Hot=false;
                break;
            case ncLeave when maxTracking:
                maxTracking=false;
                if(!maxPressed) key.Hot=false;
                return true;
            case ncDown or ncDouble when m.WParam==HitMax:
                Capture=true;
                maxPressed=Capture;
                key.Hot=maxPressed;
                return true;
            case move when maxPressed:
                key.Hot=OverMax(MessagePoint(m));
                return true;
            case up or ncUp when maxPressed:
                bool inside=OverMax(m.Msg==up?MessagePoint(m):PointToClient(MessagePoint(m)));
                bool click=inside && Capture;
                CancelMaxPress();
                if(click) key.PerformClick();
                return true;
            case cancel or captureChanged:
                CancelMaxPress();
                break;
        }
        return false;
    }

    private void BuildHeader()
    {
        var bar=topBar=new CaptionPanel{Dock=DockStyle.Top,Height=d.U(TopHeight),BackColor=d.Canvas};
        Controls.Add(bar);
        using var appIcon=TrayVisual.Load(TrayStatus.Idle,TrayBadge.None,d.U(30));
        var wordmark=new CaptionText{Name="Brand",Text=compactRail?"":"CuaMux",AccessibleName="CuaMux",Image=appIcon.ToBitmap(),
            Font=d.Brand,ForeColor=d.Ink,ImageAlign=ContentAlignment.MiddleLeft,TextAlign=ContentAlignment.MiddleRight};
        wordmark.Disposed+=(_,_)=>wordmark.Image?.Dispose();
        heading=new CaptionText{Name="Heading",Font=d.Title,ForeColor=d.Ink};
        description=new CaptionText{Name="Description",Font=d.Small,ForeColor=d.Hint};
        bar.Controls.AddRange([wordmark,heading,description]);
        var emergency=B("emergency",ToggleStop,danger:true,width:Labels.Language=="zh"?136:188,font:d.Emergency);
        var pause=B("pause",()=>TogglePause(page=="sessions"),width:116,font:d.ActionFont);
        hotkeyStatus=new CaptionText{Name="HotkeyStatus",Font=d.Small,ForeColor=d.Hint};
        hotkeyLabel=new CaptionText{Name="ActiveHotkey",Font=d.ButtonFont,ForeColor=d.Ink};
        bar.Controls.AddRange([emergency,pause,hotkeyStatus,hotkeyLabel]);
        CaptionKey? minimize=null,close=null;
        Button trayKey;
        void ToTray()=>Send(new(PanelAction.Hide));
        if(customCaption)
        {
            CaptionKey Key(string id,Action invoke)
            {
                var key=new CaptionKey(d,id){AccessibleName=T(id),Name=id};
                key.Click+=(_,_)=>invoke();
                bar.Controls.Add(key);
                return key;
            }
            trayKey=Key("hide",ToTray);
            minimize=Key("minimize",()=>SystemCommand(MinimizeCommand));
            maximizeKey=Key("maximize",ToggleMaximize);
            close=Key("closeWindow",()=>SystemCommand(CloseCommand));
        }
        else
        {
            // High contrast uses the native caption and an accessible text button.
            trayKey=B("hide",ToTray,width:124);
            bar.Controls.Add(trayKey);
        }
        hints.SetToolTip(trayKey,T("hide"));
        void Arrange()
        {
            int right=bar.ClientSize.Width-d.U(18),middle=bar.Height/2;
            if(maximizeKey!=null && minimize!=null && close!=null)
            {
                // Snap is anchored to the system caption, not to the 82-DIP application header.
                int width=d.U(46),top=IsZoomed(Handle)?0:d.U(6);
                right=bar.ClientSize.Width;
                foreach(var key in new[]{close,maximizeKey,minimize,trayKey})
                    key.SetBounds(right-=width,top,width,d.U(32)-top);
                right-=d.U(18);
                maximizeKey.Restore=WindowState==FormWindowState.Maximized;
            }
            int gap=d.U(10),x=d.U(Rail+8);
            if(!customCaption) right-=trayKey.Width+gap;
            int first=right-pause.Width-gap-emergency.Width;
            // Measure the actual chord and the longest localized state. Changing page,
            // pausing or losing coverage must not move the emergency button sideways.
            int textWidth=hotkeyLabel.PreferredWidth;
            int column=Math.Max(textWidth,Math.Max(hotkeyStatus.PreferredWidth,d.U(164)))+d.U(6);
            bool wide=first-gap-column-gap-x>=d.U(222);
            int y=wide?middle-d.U(19):middle-d.U(27);
            emergency.SetBounds(first,y,emergency.Width,d.U(38));
            pause.SetBounds(emergency.Right+gap,y,pause.Width,d.U(38));
            if(!customCaption) trayKey.SetBounds(pause.Right+gap,y,trayKey.Width,d.U(38));
            var align=wide?ContentAlignment.MiddleCenter:ContentAlignment.MiddleLeft;
            hotkeyStatus.TextAlign=hotkeyLabel.TextAlign=align;
            if(wide)
            {
                right=first-gap-column;
                hotkeyStatus.SetBounds(right,middle-d.U(23),column,d.U(22));
                hotkeyLabel.SetBounds(right,middle-d.U(1),column,d.U(24));
            }
            else
            {
                // The area under the caption keys is free on narrow windows.
                right=first;
                int width=hotkeyStatus.PreferredWidth+d.U(6);
                int left=Math.Min(first,bar.ClientSize.Width-width-textWidth-gap);
                hotkeyStatus.SetBounds(left,middle+d.U(12),width,d.U(24));
                hotkeyLabel.SetBounds(left+width,middle+d.U(12),textWidth+d.U(6),d.U(24));
            }
            wordmark.Text=compactRail?"":"CuaMux";
            wordmark.SetBounds(d.U(19),middle-d.U(20),d.U(compactRail?38:127),d.U(40));
            int w=Math.Max(1,right-x-gap);
            heading.SetBounds(x,middle-d.U(30),w,d.U(36));
            description.SetBounds(x,middle+d.U(5),w,d.U(24));
        }
        hotkeyLabel.TextChanged+=(_,_)=>Arrange();
        hotkeyStatus.TextChanged+=(_,_)=>Arrange();
        arrangeHeader=Arrange;
        bar.SizeChanged+=(_,_)=>Arrange();
        Arrange();
    }
}

// Let the underlying frame handle dragging and double-clicking static header space.
internal sealed class CaptionPanel : System.Windows.Forms.Panel
{
    protected override void WndProc(ref Message m)
    {
        if(m.Msg==0x84){m.Result=-1;return;}
        base.WndProc(ref m);
    }
}

internal sealed class CaptionText : Label
{
    public CaptionText()
    {
        AutoEllipsis=false;
        UseMnemonic=false;
        TextAlign=ContentAlignment.MiddleLeft;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        if(Image!=null) {base.OnPaint(e);return;}
        // Do not let Label switch to word wrapping when a subtitle barely overflows.
        var flags=TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter;
        if(TextAlign==ContentAlignment.MiddleCenter) flags|=TextFormatFlags.HorizontalCenter;
        if(Name=="Description") flags|=TextFormatFlags.EndEllipsis;
        TextRenderer.DrawText(e.Graphics,Text,Font,ClientRectangle,ForeColor,flags);
    }
    protected override void WndProc(ref Message m)
    {
        if(m.Msg==0x84){m.Result=-1;return;}
        base.WndProc(ref m);
    }
}

internal sealed class CaptionKey : Button
{
    protected override ImeMode DefaultImeMode=>ImeMode.NoControl;

    private readonly Design d;
    private readonly string id;
    private bool hot,restore;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Hot { set {if(hot!=value){hot=value;Invalidate();}} }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Restore
    {
        set
        {
            if(restore==value)return;
            restore=value;
            AccessibleName=Labels.Text(value?"restore":"maximize");
            Invalidate();
        }
    }
    public CaptionKey(Design design,string name)
    {
        d=design;id=name;
        FlatStyle=FlatStyle.Flat;
        TabStop=false;
        DoubleBuffered=true;
        BackColor=d.Canvas;
    }
    protected override void WndProc(ref Message m)
    {
        if(m.Msg==0x84 && id=="maximize"){m.Result=-1;return;}
        base.WndProc(ref m);
    }
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);Hot=true;}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);Hot=false;}
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        var ink=hot && id=="closeWindow"?Color.White:d.Ink;
        var fill=!hot?d.Canvas:id=="closeWindow"?Color.FromArgb(195,46,62):d.Current;
        Shape.Draw(g,this,fill,fill,d.U(8),1);
        int r=d.U(5),x=Width/2,y=Height/2;
        using var pen=new Pen(ink,Math.Max(1,d.U(1)));
        if(id=="hide") Symbols.Draw(g,Symbol.Tray,new Rectangle(x-d.U(9),y-d.U(9),d.U(18),d.U(18)),ink);
        else if(id=="minimize") g.DrawLine(pen,x-r,y,x+r,y);
        else if(id=="maximize")
        {
            int n=restore?d.U(2):0;
            if(restore)
            {
                g.DrawRectangle(pen,x-r+n,y-r,r*2-n,r*2-n);
                using var brush=new SolidBrush(fill);
                g.FillRectangle(brush,x-r,y-r+n,r*2-n,r*2-n);
            }
            g.DrawRectangle(pen,x-r,y-r+n,r*2-n,r*2-n);
        }
        else
        {
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.DrawLine(pen,x-r,y-r,x+r,y+r);
            g.DrawLine(pen,x+r,y-r,x-r,y+r);
        }
    }
}
