using System.Drawing.Drawing2D;

namespace CuaMux.Panel;

// Keep the native drop-down list, focus traversal and accessible selection provider.
// Paint the collapsed field and the open list items with the same palette.
internal sealed class PanelCombo : ComboBox
{
    private readonly Design d;
    // Win32 temporarily changes SelectedIndex as the pointer moves around the open list.
    // Keep the check mark, field caption and grant scope tied to the last committed value.
    internal int CommittedIndex { get; private set; }=-1;
    private bool browsing;
    public PanelCombo(Design design)
    {
        d=design;
        if(SystemInformation.HighContrast) return;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw,true);
        DrawMode=DrawMode.OwnerDrawFixed;
        ItemHeight=d.U(28);
    }

    private void Caption(Graphics g,int index,Rectangle rect,Color color)
    {
        if(index<0 || index>=Items.Count) return;
        rect.X+=d.U(8);
        rect.Width-=d.U(36);
        TextRenderer.DrawText(g,GetItemText(Items[index]),Font,rect,color,TextFormatFlags.NoPrefix |
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if(SystemInformation.HighContrast){base.OnPaint(e);return;}
        bool open=DroppedDown;
        var g=e.Graphics;
        Shape.Draw(g,this,d.Card,Focused || open?d.Accent:d.Outline,d.U(7),d.U(Focused && ShowFocusCues?2:1));
        Caption(g,CommittedIndex,ClientRectangle,Enabled?d.Ink:d.Hint);
        using var pen=new Pen(d.Hint,d.U(2)){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        int x=Width-d.U(16),y=Height/2,dy=open?-d.U(2):d.U(2);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.DrawLines(pen,new Point[]{new(x-d.U(4),y-dy),new(x,y+dy),new(x+d.U(4),y-dy)});
    }
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if(SystemInformation.HighContrast){base.OnDrawItem(e);return;}
        var g=e.Graphics;
        bool hot=e.State.HasFlag(DrawItemState.Selected);
        Color color=hot?d.Selected:d.Ink;
        using var background=new SolidBrush(hot?d.Tint:d.Card);
        g.FillRectangle(background,e.Bounds);
        Caption(g,e.Index,e.Bounds,color);
        if(e.Index!=CommittedIndex || e.Index<0) return;
        int x=e.Bounds.Right-d.U(16),y=e.Bounds.Top+e.Bounds.Height/2;
        using var pen=new Pen(d.Accent,d.U(2)){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.DrawLines(pen,new Point[]{new(x-d.U(5),y),new(x-d.U(2),y+d.U(3)),new(x+d.U(5),y-d.U(4))});
    }
    protected override void OnDropDown(EventArgs e)
    {
        browsing=true;
        base.OnDropDown(e);
        Invalidate();
    }
    protected override void OnSelectionChangeCommitted(EventArgs e)
    {
        CommittedIndex=SelectedIndex;
        base.OnSelectionChangeCommitted(e);
        Invalidate();
    }
    protected override void OnDropDownClosed(EventArgs e)
    {
        browsing=false;
        if(SelectedIndex!=CommittedIndex) SelectedIndex=CommittedIndex;
        base.OnDropDownClosed(e);
        Invalidate();
    }
    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        if(!browsing) CommittedIndex=SelectedIndex;
        base.OnSelectedIndexChanged(e);
        Invalidate();
    }
    protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);Invalidate();}
    protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);Invalidate();}
    protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
    {
        if(keyData==Keys.Escape && DroppedDown){SelectedIndex=CommittedIndex;DroppedDown=false;return true;}
        return base.ProcessCmdKey(ref msg,keyData);
    }
}
