using CuaMux.Panel.Core;
namespace CuaMux.Panel;

// Keep real, named DataGridView cells for keyboard navigation and UI Automation.
// Only the grouped header and the marks have custom drawing.
internal sealed class PermissionGrid : DataGridView
{
    private readonly Design d;
    private readonly bool profiles;
    private PermissionColumn[] columns=[];
    private int hover=-1;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool HideEmpty {get;set;}
    internal event Action<string>? ExpandCategory;
    internal event Action<int,int>? Activate;
    internal event Action? Rename;
    public string? Selection=>CurrentRow?.Tag as string;

    public PermissionGrid(Design design,bool profiles,string name,bool hide)
    {
        d=design;
        this.profiles=profiles;
        HideEmpty=hide;
        Name="GroupTable";AccessibleName=name;
        Dock=DockStyle.Fill;Margin=Padding.Empty;
        DoubleBuffered=true;ReadOnly=true;MultiSelect=false;
        AllowUserToAddRows=AllowUserToDeleteRows=AllowUserToResizeRows=AllowUserToResizeColumns=false;
        RowHeadersVisible=false;BorderStyle=BorderStyle.None;
        BackgroundColor=d.Card;GridColor=d.Line;CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal;
        SelectionMode=DataGridViewSelectionMode.FullRowSelect;
        ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        ColumnHeadersHeight=d.U(profiles?44:88);
        RowTemplate.Height=d.U(37);
        Font=d.Small;
        DefaultCellStyle=new(){BackColor=d.Card,ForeColor=d.Ink,SelectionBackColor=d.Current,
            SelectionForeColor=d.Selected,Alignment=DataGridViewContentAlignment.MiddleCenter};
        d.StyleScroll(this);
    }

    public void LoadColumns(string label,PermissionColumn[] next)
    {
        hover=-1;
        columns=[];
        Rows.Clear();
        Columns.Clear();
        DataGridViewTextBoxColumn Column(string id,string title,int width)=>new()
        {
            Name=id,HeaderText=title,ToolTipText=title,Width=width,SortMode=DataGridViewColumnSortMode.NotSortable
        };
        var first=Column("item",label,d.U(158));
        first.Frozen=true;
        Columns.Add(first);
        var definitions=new List<DataGridViewColumn>();
        var counts=next.CountBy(c=>(c.Section,c.Band)).ToDictionary();
        foreach(var col in next)
        {
            int minimum=d.U(78);
            if(col.Detail)
                minimum=Math.Clamp((TextRenderer.MeasureText(col.Band,d.Small).Width+d.U(26))/counts[(col.Section,col.Band)],minimum,d.U(214));
            int width=Math.Clamp(TextRenderer.MeasureText(col.Caption,d.Small).Width+d.U(22),
                profiles?d.U(118):minimum,d.U(234));
            definitions.Add(Column(col.Id,col.Title,width));
        }
        if(definitions.Count>0) Columns.AddRange(definitions.ToArray());
        columns=next;
    }

    protected override void OnCellMouseEnter(DataGridViewCellEventArgs e)
    {
        base.OnCellMouseEnter(e);
        Hover(e.RowIndex);
    }
    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        Hover(-1);
    }
    private void Hover(int row)
    {
        if(row==hover) return;
        int previous=hover;hover=row;
        if(previous>=0 && previous<RowCount) InvalidateRow(previous);
        if(row>=0 && row<RowCount) InvalidateRow(row);
    }

    protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
    {
        if(e.RowIndex<0){e.Handled=true;return;}
        if(e.ColumnIndex<0 || e.Graphics is not {} g){base.OnCellPainting(e);return;}
        var box=e.CellBounds;
        var clip=Rectangle.Intersect(box,e.ClipBounds);
        if(e.ColumnIndex>0)
            clip=Rectangle.Intersect(clip,new Rectangle(Columns[0].Width,0,Width,Height));
        if(clip.Width<=0 || clip.Height<=0){e.Handled=true;return;}
        var bounds=g.Save();
        g.SetClip(clip,System.Drawing.Drawing2D.CombineMode.Intersect);
        bool selected=e.State.HasFlag(DataGridViewElementStates.Selected);
        var ink=selected?d.Selected:d.Ink;
        using var bg=new SolidBrush(selected?d.Current:e.RowIndex==hover?d.Soft:d.Card);
        g.FillRectangle(bg,box);
        using var line=new Pen(d.Line);
        g.DrawLine(line,box.Left,box.Bottom-1,box.Right,box.Bottom-1);
        if(e.ColumnIndex==0) g.DrawLine(line,box.Right-1,box.Top,box.Right-1,box.Bottom);
        string mark=e.Value as string??"";
        if(mark=="✓" && e.ColumnIndex>0)
        {
            int x=box.Left+box.Width/2,y=box.Top+box.Height/2;
            var state=g.Save();
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var pen=new Pen(selected?ink:d.Good,d.U(3));
            g.DrawLines(pen,new Point[]{new(x-d.U(7),y),new(x-d.U(2),y+d.U(5)),new(x+d.U(8),y-d.U(6))});
            g.Restore(state);
        }
        else if(e.ColumnIndex==0 || mark!="—" || !HideEmpty)
            TextRenderer.DrawText(g,mark,d.Small,Rectangle.Inflate(box,-d.U(4),0),
                !selected && mark=="—"?d.Hint:ink,TextFlags|TextFormatFlags.HorizontalCenter);
        if(Focused && CurrentCellAddress==new Point(e.ColumnIndex,e.RowIndex))
            ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(box,-2,-2),ink,bg.Color);
        g.Restore(bounds);
        e.Handled=true;
    }
    private const TextFormatFlags TextFlags=TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|
        TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix|TextFormatFlags.PreserveGraphicsClipping;

    protected override void OnScroll(ScrollEventArgs e)
    {
        base.OnScroll(e);
        if(e.ScrollOrientation==ScrollOrientation.HorizontalScroll)
            Invalidate(new Rectangle(0,0,Width,ColumnHeadersHeight));
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if(VerticalScrollBar.Visible || !HorizontalScrollBar.Visible){base.OnMouseWheel(e);return;}
        int max=Columns.GetColumnsWidth(DataGridViewElementStates.Visible)-ClientSize.Width;
        HorizontalScrollingOffset=Math.Clamp(HorizontalScrollingOffset-e.Delta*d.U(116)/120,0,Math.Max(0,max));
        if(e is HandledMouseEventArgs handled) handled.Handled=true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if(ColumnCount==0 || columns.Length+1!=ColumnCount || e.ClipRectangle.Top>=ColumnHeadersHeight) return;
        int frozen=Columns[0].Width,end=ClientSize.Width-(VerticalScrollBar.Visible?VerticalScrollBar.Width:0);
        int h=ColumnHeadersHeight,step=h/3;
        using var line=new Pen(d.Line);
        using var fill=new SolidBrush(d.Soft);
        var g=e.Graphics;
        g.FillRectangle(fill,0,0,end,h);
        void Header(string text,int left,int right,int top,int bottom,bool action=false)
        {
            int a=Math.Max(left,top==0 && bottom==h && left==0 && right==frozen?0:frozen),b=Math.Min(right,end);
            if(b<=a) return;
            g.DrawLine(line,a,bottom-1,b,bottom-1);
            if(right<=end) g.DrawLine(line,right-1,top,right-1,bottom-1);
            int width=Math.Min(b-a,TextRenderer.MeasureText(text,d.Small).Width+d.U(10));
            int x=PermissionMatrix.HeaderLeft(left,right,a,b,width);
            TextRenderer.DrawText(g,text,d.Small,new Rectangle(x,top,width,bottom-top),
                action?d.Accent:d.Ink,TextFlags|TextFormatFlags.HorizontalCenter);
        }
        int[] edges=new int[ColumnCount];
        edges[0]=frozen-HorizontalScrollingOffset;
        for(int i=0;i<columns.Length;i++) edges[i+1]=edges[i]+Columns[i+1].Width;
        for(int i=0;i<columns.Length;)
        {
            var col=columns[i];
            int last=i+1;
            while(last<columns.Length && columns[last].Section==col.Section) last++;
            if(!profiles)
                Header(col.Section+(col.Detail?"  ▴":""),edges[i],edges[last],0,step,col.Detail);
            for(int j=i;j<last;)
            {
                int stop=j+1;
                while(stop<last && columns[stop].Band==columns[j].Band) stop++;
                bool settings=col.Category!=null;
                if(settings)
                    Header(columns[j].Band+(col.Detail?"":"  ▾"),edges[j],edges[stop],step,2*step,true);
                for(int k=j;k<stop;k++)
                    Header(columns[k].Caption,edges[k],edges[k+1],profiles?0:settings?2*step:step,h);
                j=stop;
            }
            i=last;
        }
        Header(Columns[0].HeaderText,0,frozen,0,h);
    }

    protected override void OnCellMouseClick(DataGridViewCellMouseEventArgs e)
    {
        base.OnCellMouseClick(e);
        if(e.Button!=MouseButtons.Left || e.ColumnIndex<1) return;
        if(e.RowIndex>=0){Activate?.Invoke(e.RowIndex,e.ColumnIndex);return;}
        var col=columns[e.ColumnIndex-1];
        if(col.Category!=null && (col.Detail || e.Y>=ColumnHeadersHeight/3) && e.Y<ColumnHeadersHeight/3*2)
            ExpandCategory?.Invoke(col.Category);
    }
    protected override void OnCellMouseDoubleClick(DataGridViewCellMouseEventArgs e)
    {
        base.OnCellMouseDoubleClick(e);
        if(e.Button==MouseButtons.Left && e.RowIndex>=0 && e.ColumnIndex==0) Rename?.Invoke();
    }
    protected override bool ProcessDataGridViewKey(KeyEventArgs e)=>HandleKey(e) || base.ProcessDataGridViewKey(e);
    protected override bool ProcessDialogKey(Keys keyData)=>HandleKey(new(keyData)) || base.ProcessDialogKey(keyData);
    private bool HandleKey(KeyEventArgs e)
    {
        if(CurrentCell is {} cell)
        {
            int index=cell.ColumnIndex;
            if(e.KeyData==Keys.F2 || e.KeyData==Keys.Enter && index==0){Rename?.Invoke();return true;}
            if(index>0 && e.KeyData is Keys.Space or Keys.Enter or (Keys.Control|Keys.Enter))
            {
                if(e.Control && columns[index-1].Category is {} key) ExpandCategory?.Invoke(key);
                else if(!e.Control) Activate?.Invoke(cell.RowIndex,index);
                return true;
            }
        }
        return false;
    }
}
