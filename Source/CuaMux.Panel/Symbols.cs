using System.Drawing.Drawing2D;

namespace CuaMux.Panel;

// A single 24-unit icon set. Paths scale with each monitor and inherit the button ink.
internal enum Symbol { None, Windows, Shield, Dashboard, Sliders, Up, Down, Tray, Pause, Play,
    Stop, Reset, Gear, Info, Keyboard, Pulse, Queue, Timer, FoldRail, ExpandRail }

internal static class Symbols
{
    public static void Draw(Graphics g,Symbol symbol,Rectangle bounds,Color ink)
    {
        var state=g.Save();
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TranslateTransform(bounds.X,bounds.Y);
        g.ScaleTransform(bounds.Width/24f,bounds.Height/24f);
        using var p=new Pen(ink,1.9f){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round};
        void Line(params Point[] points)=>g.DrawLines(p,points);
        void Box(int x,int y,int w,int h,int radius=2)
        {
            using var box=Shape.Round(new Rectangle(x,y,w,h),radius);
            g.DrawPath(p,box);
        }
        switch(symbol)
        {
            case Symbol.FoldRail:
            case Symbol.ExpandRail:
                Box(2,4,20,16,3);Line(new(9,5),new(9,19));
                if(symbol==Symbol.FoldRail) Line(new(17,9),new(14,12),new(17,15));
                else Line(new(14,9),new(17,12),new(14,15));
                break;
            case Symbol.Windows:
                Box(3,3,15,13);Line(new(7,20),new(20,20),new(21,19),new(21,8));
                Line(new(4,7),new(17,7));break;
            case Symbol.Shield:
                using(var path=new GraphicsPath())
                {
                    path.AddLines(new Point[]{new(3,6),new(12,2),new(21,6)});
                    path.AddBezier(21,6,21,16,19,18,12,22);
                    path.AddBezier(12,22,5,18,3,16,3,6);
                    g.DrawPath(p,path);
                }
                Line(new(8,12),new(11,15),new(16,9));break;
            case Symbol.Dashboard:
                Box(3,3,7,7);Box(14,3,7,7);Box(3,14,7,7);Box(14,14,7,7);break;
            case Symbol.Sliders:
                Line(new(3,7),new(6,7));Line(new(12,7),new(21,7));g.DrawEllipse(p,6,4,6,6);
                Line(new(3,17),new(12,17));Line(new(18,17),new(21,17));g.DrawEllipse(p,12,14,6,6);break;
            case Symbol.Gear:
                g.DrawEllipse(p,4,4,16,16);
                g.DrawEllipse(p,9,9,6,6);
                g.TranslateTransform(12,12);
                p.Width=3;
                for(int i=0;i<8;i++) {g.DrawLine(p,0,-8,0,-10);g.RotateTransform(45);}
                break;
            case Symbol.Keyboard:
                Box(1,5,22,14);
                for(int y=9;y<14;y+=4)
                for(int x=5;x<=19;x+=5) g.DrawLine(p,x,y,x+.3f,y);
                Line(new(8,16),new(16,16));break;
            case Symbol.Info:
                g.DrawEllipse(p,2,2,20,20);Line(new(11,11),new(12,11),new(12,17));
                g.DrawLine(p,12,7,12,7.4f);break;
            case Symbol.Up:Line(new(5,15),new(12,8),new(19,15));break;
            case Symbol.Down:Line(new(5,9),new(12,16),new(19,9));break;
            case Symbol.Tray:
                Line(new(5,7),new(12,14),new(19,7));
                Line(new(4,19),new(20,19));break;
            case Symbol.Pause:
                using(var bars=new SolidBrush(ink))
                {
                    g.FillRectangle(bars,5,4,4,16);g.FillRectangle(bars,15,4,4,16);
                }
                break;
            case Symbol.Play:Line(new(6,3),new(20,12),new(6,21),new(6,3));break;
            case Symbol.Stop:
                g.DrawPolygon(p,new Point[]{new(8,2),new(16,2),new(22,8),new(22,16),new(16,22),new(8,22),new(2,16),new(2,8)});
                using(var fill=new SolidBrush(ink))g.FillRectangle(fill,8,8,8,8);
                break;
            case Symbol.Reset:
                g.DrawArc(p,3,3,18,18,210,290);Line(new(4,3),new(4,9),new(10,9));break;
            case Symbol.Pulse:Line(new(2,12),new(7,12),new(10,4),new(14,20),new(17,12),new(22,12));break;
            case Symbol.Queue:
                for(int y=5;y<=19;y+=7){Line(new(3,y),new(5,y));Line(new(10,y),new(21,y));}break;
            case Symbol.Timer:
                g.DrawEllipse(p,4,6,16,16);Line(new(10,2),new(14,2));Line(new(18,8),new(20,6));
                Line(new(12,14),new(15,10));break;
        }
        g.Restore(state);
    }
}

internal sealed class SectionIcon(Design design,Symbol symbol,Tone tone) : Control
{
    internal void SetTone(Tone value) { if(tone!=value){tone=value;Invalidate();} }
    protected override void OnPaint(PaintEventArgs e)
    {
        var (fill,ink)=design.ToneColors(tone);
        int side=Math.Min(Width,Height);
        var box=new Rectangle((Width-side)/2,(Height-side)/2,side,side);
        using var brush=new SolidBrush(fill);
        using var shape=Shape.Round(box,design.U(10));
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        e.Graphics.FillPath(brush,shape);
        var inset=design.U(7);
        Symbols.Draw(e.Graphics,symbol,Rectangle.Inflate(box,-inset,-inset),ink);
    }
}
