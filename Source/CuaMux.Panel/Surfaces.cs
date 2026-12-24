using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace CuaMux.Panel;

internal enum Tone { Neutral, Action, Positive, Pending, Critical }

// Radius and stroke widths are specified in device pixels by the caller.
internal static class Shape
{
    public static GraphicsPath Round(RectangleF bounds,float radius)
    {
        var path=new GraphicsPath();
        radius=Math.Min(radius,Math.Min(bounds.Width,bounds.Height)/2);
        // The path takes the size of each corner ellipse, not its radius.
        path.AddRoundedRectangle(bounds,new SizeF(radius*2,radius*2));
        return path;
    }

    public static void Badge(Graphics g,Design d,Rectangle bounds,string text,Tone tone)
    {
        if(bounds.Width<2 || bounds.Height<2) return;
        var colors=d.ToneColors(tone);
        using var brush=new SolidBrush(colors.Fill);
        using var shape=Round(bounds,d.U(7));
        var mode=g.SmoothingMode;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.FillPath(brush,shape);
        g.SmoothingMode=mode;
        TextRenderer.DrawText(g,text,d.Small,bounds,colors.Ink,TextFormatFlags.NoPrefix |
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    public static void Draw(Graphics g,Control owner,Color fill,Color stroke,int radius,int width)
    {
        if(owner.Width<=width || owner.Height<=width) return;
        g.Clear(owner.Parent?.BackColor??fill);
        var bounds=new RectangleF(width/2f,width/2f,owner.Width-width,owner.Height-width);
        using var path=Round(bounds,radius);
        using var brush=new SolidBrush(fill);
        using var pen=new Pen(stroke,width);
        var mode=g.SmoothingMode;
        var offset=g.PixelOffsetMode;
        g.PixelOffsetMode=PixelOffsetMode.Half;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.FillPath(brush,path);
        g.DrawPath(pen,path);
        g.SmoothingMode=mode;
        g.PixelOffsetMode=offset;
    }
}

// Clip the child too, so column headers, selection fills and tile backgrounds
// cannot draw square corners on top of the border.
internal sealed class Surface : System.Windows.Forms.Panel
{
    private readonly Design d;
    private readonly Control child;
    private readonly int radius;
    public Surface(Design design,Control content)
    {
        d=design;
        child=content;
        DoubleBuffered=true;
        ResizeRedraw=true;
        radius=d.U(child is TextBox?9:15);
        BackColor=d.Card;
        Padding=d.Pad(1);
        Controls.Add(child);
        child.SizeChanged+=(_,_)=>ClipChild();
        ClipChild();
    }
    private void ClipChild()
    {
        if(child is TextBox || child.Width<2 || child.Height<2 || SystemInformation.HighContrast) return;
        using var path=Shape.Round(child.ClientRectangle,radius-Padding.Left);
        child.Region=new Region(path);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var edge=child is TextBox ? (ContainsFocus?d.Accent:d.Outline) : d.Line;
        if(SystemInformation.HighContrast)
            ControlPaint.DrawBorder(e.Graphics,ClientRectangle,edge,ButtonBorderStyle.Solid);
        else Shape.Draw(e.Graphics,this,d.Card,edge,radius,d.U(1));
    }
    protected override void OnEnter(EventArgs e) {base.OnEnter(e);Invalidate();}
    protected override void OnLeave(EventArgs e) {base.OnLeave(e);Invalidate();}
}

// ButtonBase disables the IME on focus. Setting ImeMode on an instance still
// leaves that default in effect when WinForms checks whether IME is supported.
internal sealed class PanelCheckBox : CheckBox
{
    protected override ImeMode DefaultImeMode=>ImeMode.NoControl;
}

// Keep Button's keyboard, dialog, UI Automation and high-contrast behavior.
internal sealed class PanelButton : Button
{
    protected override ImeMode DefaultImeMode=>ImeMode.NoControl;

    private readonly Design d;
    private bool hot,held;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Symbol Symbol { get;set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool IconOnly { get;set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool? Expanded { get;set; }
    private int count;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int Count
    {
        set {if(value!=count){count=value;Invalidate();}}
    }
    public PanelButton(Design design)
    {
        d=design;
        DoubleBuffered=true;
        ResizeRedraw=true;
    }
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hot=true;Invalidate();}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hot=false;Invalidate();}
    protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);held=e.Button==MouseButtons.Left;Invalidate();}
    protected override void OnMouseUp(MouseEventArgs e){held=false;Invalidate();base.OnMouseUp(e);}
    protected override void OnMouseCaptureChanged(EventArgs e){base.OnMouseCaptureChanged(e);if(!Capture){held=false;Invalidate();}}
    protected override void OnPaint(PaintEventArgs e)
    {
        if(SystemInformation.HighContrast){base.OnPaint(e);return;}
        Color fill=Enabled?BackColor:d.Soft;
        if(Enabled && hot)
        {
            int strength=held?32:17;
            int Mix(int a,int b)=>a+(b-a)*strength/100;
            fill=Color.FromArgb(Mix(fill.R,ForeColor.R),Mix(fill.G,ForeColor.G),Mix(fill.B,ForeColor.B));
        }
        bool focus=Focused && (ShowFocusCues || DialogResult==DialogResult.Cancel);
        var edge=focus?d.Accent:!Enabled?d.Line:FlatAppearance.BorderSize!=0?FlatAppearance.BorderColor:fill;
        Shape.Draw(e.Graphics,this,fill,edge,d.U(8),d.U(focus?2:1));
        var bounds=Rectangle.Inflate(ClientRectangle,-d.U(4),0);
        bounds.X+=Padding.Left;
        bounds.Width-=Padding.Horizontal;
        Color ink=Enabled?ForeColor:d.Hint;
        if(Symbol!=Symbol.None)
        {
            bool left=TextAlign==ContentAlignment.MiddleLeft;
            int size=d.U(left?19:18),gap=d.U(8);
            int x=left?bounds.Left:IconOnly?(Width-size)/2:
                (Width-size-gap-TextRenderer.MeasureText(e.Graphics,Text,Font,Size.Empty,TextFormatFlags.NoPadding).Width)/2;
            Symbols.Draw(e.Graphics,Symbol,new(x,(Height-size)/2,size,size),ink);
            if(IconOnly) return;
            int offset=left?size+gap:size+gap-d.U(3);
            bounds.X+=offset;bounds.Width-=offset;
        }
        if(Expanded is bool open)
        {
            Symbols.Draw(e.Graphics,open?Symbol.Down:Symbol.Up,new(Width-d.U(24),(Height-d.U(14))/2,d.U(14),d.U(14)),ink);
            bounds.Width-=d.U(20);
        }
        if(count>0)
        {
            int w=d.U(count>9?29:22);
            Shape.Badge(e.Graphics,d,new(Width-w-d.U(8),(Height-d.U(21))/2,w,d.U(21)),
                count>99?"99+":count.ToString(),Tone.Action);
            bounds.Width-=w+d.U(8);
        }
        var align=TextAlign==ContentAlignment.MiddleLeft ? TextFormatFlags.Left|TextFormatFlags.NoPadding :
            TextFormatFlags.HorizontalCenter;
        TextRenderer.DrawText(e.Graphics,Text,Font,bounds,ink,align |
            TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
            TextFormatFlags.SingleLine);
    }
}
