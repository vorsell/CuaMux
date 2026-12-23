using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace CuaMux.Panel;

internal sealed class Design(int dpi,string theme) : IDisposable
{
    private static bool SystemDark()=>Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is 0;
    private readonly bool contrast=SystemInformation.HighContrast;
    private readonly bool dark=theme=="dark" || theme=="system" && SystemDark();
    private Color Pick(int light,int night,Color system)=>contrast?system:Color.FromArgb((dark?night:light)|unchecked((int)0xff000000));
    public Color Canvas=>Pick(0xEDF4F9,0x101722,SystemColors.Control);
    public Color Card=>Pick(0xFFFFFF,0x1B2534,SystemColors.Window);
    public Color Ink=>Pick(0x19283D,0xF0F5FC,SystemColors.WindowText);
    public Color Hint=>Pick(0x596B81,0xACBED4,SystemColors.WindowText);
    public Color Line=>Pick(0xDFE8EF,0x314054,SystemColors.WindowFrame);
    public Color Outline=>Pick(0xB9CADA,0x566C86,SystemColors.WindowFrame);
    public Color Accent=>Pick(0x2057B6,0xA1C5FF,SystemColors.HotTrack);
    public Color Tint=>Pick(0xDEEBFF,0x283F60,SystemColors.Highlight);
    public Color Soft=>Pick(0xF5F8FC,0x202E40,SystemColors.Control);
    public Color Current=>Pick(0xD8E7F5,0x253B56,SystemColors.Highlight);
    public Color Solid=>Pick(0x215BC4,0x285CC1,SystemColors.Highlight);
    public Color SolidInk=>contrast?SystemColors.HighlightText:Color.White;
    public (Color Fill,Color Ink) ToneColors(Tone tone)=>contrast?(SystemColors.Window,SystemColors.WindowText):tone switch
    {
        Tone.Positive=>(Pick(0xDCF6ED,0x183F3A,default),Good),
        Tone.Pending=>(Pick(0xFFF0D6,0x45351F,default),Pick(0x8F5306,0xFFCA7B,default)),
        Tone.Action=>(Tint,Accent),
        Tone.Critical=>(Pick(0xFCE6E9,0x4A2934,default),Danger),
        _=>(Soft,Hint)
    };
    public Color Selected=>contrast?SystemColors.HighlightText:Accent;
    public Color Good=>Pick(0x087458,0x6FE1BC,SystemColors.WindowText);
    public Color Danger=>Pick(0xB32938,0xFB9196,SystemColors.WindowText);
    public readonly Font Normal=new("Microsoft YaHei UI",9.5f);
    public readonly Font ButtonFont=new("Microsoft YaHei UI",10);
    public readonly Font ActionFont=new("Microsoft YaHei UI",10.5f);
    public readonly Font Emergency=new("Microsoft YaHei UI",11.5f,FontStyle.Bold);
    public readonly Font Strong=new("Microsoft YaHei UI",10,FontStyle.Bold);
    public readonly Font Title=new("Microsoft YaHei UI",18,FontStyle.Bold);
    public readonly Font Brand=new("Microsoft YaHei UI",14,FontStyle.Bold);
    public readonly Font Section=new("Microsoft YaHei UI",11.5f,FontStyle.Bold);
    public readonly Font Metric=new("Microsoft YaHei UI",16,FontStyle.Bold);
    public readonly Font Small=new("Microsoft YaHei UI",9);
    public int U(int x)=>(int)Math.Round(x*dpi/96d);
    public Padding Pad(int x)=>new(U(x));
    public void Dispose()
    {
        Normal.Dispose();Strong.Dispose();Title.Dispose();Small.Dispose();
        ButtonFont.Dispose();ActionFont.Dispose();Emergency.Dispose();
        Brand.Dispose();Section.Dispose();Metric.Dispose();
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window,int id,ref int value,int size);
    [DllImport("uxtheme.dll",CharSet=CharSet.Unicode)]
    private static extern int SetWindowTheme(nint window,string name,string? options);
    public void StyleScroll(Control control)
    {
        if(dark && !contrast && OperatingSystem.IsWindowsVersionAtLeast(10))
            control.HandleCreated+=(_,_)=>SetWindowTheme(control.Handle,"DarkMode_Explorer",null);
    }
    public void Style(Form form)
    {
        form.BackColor=Canvas;form.ForeColor=Ink;form.Font=Normal;
        // Keep native resize, snap, system menu and caption buttons. Older DWM versions
        // ignore unsupported attributes. Return all colors to Windows in high contrast.
        void Set(int attribute,int value)=>DwmSetWindowAttribute(form.Handle,attribute,ref value,sizeof(int));
        int ColorRef(Color c)=>contrast?-1:ColorTranslator.ToWin32(c);
        Set(20,dark && !contrast?1:0); // immersive dark mode
        Set(33,contrast?0:2);          // rounded corners
        Set(34,ColorRef(Line));        // outer border
        Set(35,ColorRef(Canvas));
        Set(36,ColorRef(Ink));
    }

    public TableLayoutPanel Stack(params int[] heights)
    {
        var box=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=heights.Length,
            Margin=Padding.Empty,Padding=Padding.Empty};
        box.ColumnStyles.Add(new(SizeType.Percent,100));
        foreach(int n in heights) box.RowStyles.Add(n>0?new(SizeType.Absolute,U(n)):new(SizeType.Percent,-n));
        return box;
    }
    public TableLayoutPanel Row(params int[] widths)
    {
        var row=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=widths.Length,RowCount=1,Margin=Padding.Empty};
        row.RowStyles.Add(new(SizeType.Percent,100));
        foreach(int w in widths)
            row.ColumnStyles.Add(w==0?new(SizeType.AutoSize):w>0?new(SizeType.Absolute,U(w)):new(SizeType.Percent,-w));
        return row;
    }
    public FlowLayoutPanel Bar(params Control[] items)
    {
        // This row only positions its children. A null name lets WinForms use the
        // preceding label as the row's name, so Narrator repeats the entire prompt.
        var bar=new FlowLayoutPanel{AccessibleName=string.Empty,Dock=DockStyle.Fill,WrapContents=false,
            Margin=Padding.Empty,AutoScroll=true};
        bar.Controls.AddRange(items);return bar;
    }
    public Label Label(string name,string text,Font? font=null,Color? color=null)=>new()
    {
        Name=name,Text=text,TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false,AutoEllipsis=true,
        Dock=DockStyle.Fill,Margin=Padding.Empty,Font=font??Normal,ForeColor=color??Ink
    };
    public PanelButton Button(string id,string text,Action? action,int width=0,bool accent=false,bool danger=false,Font? font=null)
    {
        font??=ButtonFont;
        var button=new PanelButton(this){Name=id,AccessibleName=text,Text=text,UseMnemonic=false,
            Height=U(36),Width=U(width==0?Math.Max(76,TextRenderer.MeasureText(text,font).Width*96/dpi+28):width),
            BackColor=accent?Tint:Card,ForeColor=accent?Selected:Ink,Font=font,FlatStyle=FlatStyle.Flat,
            Cursor=Cursors.Hand,Margin=new(0,U(4),U(8),U(2)),AutoEllipsis=true};
        button.FlatAppearance.BorderColor=Line;
        button.FlatAppearance.BorderSize=accent?0:1;
        if(danger && !contrast)
        {
            button.BackColor=Color.FromArgb(193,44,62);button.ForeColor=Color.White;
            button.FlatAppearance.BorderSize=0;
        }
        if(action!=null) button.Click+=(_,_)=>action();
        return button;
    }

    public PanelCombo Combo(string key,int width,string[] items,int index,Action<int> changed)
    {
        var box=new PanelCombo(this){Name=key,AccessibleName=Labels.Text(key),Width=U(width),Font=Normal,
            FlatStyle=contrast?FlatStyle.Standard:FlatStyle.Flat,DropDownStyle=ComboBoxStyle.DropDownList,
            BackColor=Card,ForeColor=Ink,Margin=new(0,U(5),U(8),0)};
        if(key is "language" or "setting.gui.language")
        {
            int wanted=items.Max(s=>TextRenderer.MeasureText(s,Normal).Width)+U(40)+SystemInformation.VerticalScrollBarWidth;
            box.DropDownWidth=Math.Clamp(wanted,box.Width,U(640));
        }
        box.Items.AddRange(items);box.SelectedIndex=index;
        box.SelectionChangeCommitted+=(_,_)=>changed(box.CommittedIndex);
        return box;
    }
    public Surface Frame(Control content)=>new(this,content){Dock=DockStyle.Fill,Margin=Padding.Empty};

    public NumericUpDown Number(string id,int value,int max=2592000)=>new()
    {
        Name=id,AccessibleName=Labels.Text(id),Minimum=1,Maximum=max,Value=value,Width=U(112),
        Margin=new(0,U(9),U(8),0),BackColor=Card,ForeColor=Ink,Font=Normal,BorderStyle=BorderStyle.FixedSingle
    };
}

// Preserve selection by opaque ID across refreshes. Never reuse a displayed row number as authority.
internal sealed class Grid : DataGridView
{
    public string? Key=>SelectedRows.Count==1 ? SelectedRows[0].Tag as string:null;
    private readonly Design design;
    public Grid(Design d,string id,params (string Name,int Weight)[] columns)
    {
        design=d;
        Name=id;AccessibleName=Labels.Text(id);
        Dock=DockStyle.Fill;Margin=Padding.Empty;ReadOnly=true;AllowUserToAddRows=AllowUserToDeleteRows=false;
        AllowUserToResizeRows=false;AutoGenerateColumns=false;RowHeadersVisible=false;
        SelectionMode=DataGridViewSelectionMode.FullRowSelect;MultiSelect=false;
        BackgroundColor=d.Card;GridColor=d.Line;BorderStyle=BorderStyle.None;
        CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal;ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.None;
        EnableHeadersVisualStyles=false;DoubleBuffered=true;AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
        ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        ColumnHeadersHeight=d.U(38);RowTemplate.Height=d.U(44);
        DefaultCellStyle=new(){BackColor=d.Card,ForeColor=d.Ink,SelectionBackColor=d.Tint,SelectionForeColor=d.Selected,
            Padding=new(d.U(6),0,d.U(2),0),Font=d.Small};
        ColumnHeadersDefaultCellStyle=new(){BackColor=d.Soft,ForeColor=d.Hint,Font=d.Small,
            SelectionBackColor=d.Soft,SelectionForeColor=d.Hint,Padding=new(d.U(6),0,0,0)};
        foreach(var col in columns) Columns.Add(new DataGridViewTextBoxColumn{Name=col.Name,HeaderText=Labels.Text(col.Name),
            FillWeight=col.Weight,MinimumWidth=d.U(56),SortMode=DataGridViewColumnSortMode.NotSortable});
    }

    public void LoadRows(IEnumerable<(string Id,string[] Cells)> values)
    {
        var list=values.ToArray();
        string? selected=Key;
        if(Rows.Count!=list.Length || list.Where((x,i)=>!Equals(x.Id,Rows[i].Tag)).Any())
        {
            Rows.Clear();
            foreach(var item in list) Rows[Rows.Add(item.Cells)].Tag=item.Id;
            ClearSelection();
            if(selected!=null) SelectId(selected);
        }
        else
        {
            for(int i=0;i<list.Length;i++)
            for(int j=0;j<list[i].Cells.Length;j++)
                if(!Equals(Rows[i].Cells[j].Value,list[i].Cells[j])) Rows[i].Cells[j].Value=list[i].Cells[j];
        }
    }
    // Keep the original cell value available to accessibility and copy operations.
    public void Badges(string column,IEnumerable<Tone> colors)
    {
        int row=0;
        foreach(var tone in colors)
        {
            var cell=Rows[row++].Cells[column];
            if(cell.Tag is Tone before && before==tone) continue;
            cell.Tag=tone;
            InvalidateCell(cell);
        }
    }
    protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
    {
        if(SystemInformation.HighContrast || e.RowIndex<0 || e.ColumnIndex<0 ||
            Rows[e.RowIndex].Cells[e.ColumnIndex].Tag is not Tone tone || e.Graphics is not {} g ||
            e.FormattedValue is not string text || text.Length==0)
        {
            base.OnCellPainting(e);
            return;
        }
        e.Paint(e.ClipBounds,DataGridViewPaintParts.All & ~DataGridViewPaintParts.ContentForeground);
        var bounds=e.CellBounds;
        int inset=design.U(6);
        int width=Math.Min(bounds.Width-inset*2,TextRenderer.MeasureText(g,text,design.Small).Width+design.U(14));
        int height=design.U(24);
        var tag=new Rectangle(bounds.X+inset,bounds.Y+(bounds.Height-height)/2,width,height);
        Shape.Badge(g,design,tag,text,tone);
        e.Handled=true;
    }
    public void SelectId(string id)
    {
        foreach(DataGridViewRow row in Rows) if(Equals(row.Tag,id))
        {
            CurrentCell=row.Cells[0];row.Selected=true;break;
        }
    }
}
