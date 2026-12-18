using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Row = System.Collections.Generic.Dictionary<string,object>;

sealed partial class PanelForm {

    string T(string key) {
        Row entry;
        return words.TryGetValue(key,out entry) ? S(entry,lang) : key;
    }
    static object Get(Row row,string key) {
        object value;
        return row!=null && row.TryGetValue(key,out value) ? value : null;
    }
    static string S(Row row,string key) { return Convert.ToString(Get(row,key)); }
    static bool Flag(Row row,string key) { return true.Equals(Get(row,key)); }
    static string When(Row row,string key) {
        object stamp=Get(row,key);
        if (stamp==null) return "—";
        return new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).AddMilliseconds(Convert.ToDouble(stamp)).ToLocalTime().ToString("MM-dd HH:mm:ss");
    }
    static string Join(object values) {
        var items=values as System.Collections.IEnumerable;
        var texts=new List<string>();
        if(items!=null)foreach(object value in items)texts.Add(Convert.ToString(value));
        return String.Join(", ",texts);
    }
    IEnumerable<Row> Rows(string key) {
        var items=Get(state,key) as System.Collections.IEnumerable;
        if(items!=null)foreach(Row row in items)yield return row;
    }
    void PaintDark(Control c) {
        c.ForeColor=Color.FromArgb(235,239,244);
        c.BackColor=(c is Button || c is TextBoxBase || c is ComboBox || c is NumericUpDown) ?
            Color.FromArgb(52,62,75) : Color.FromArgb(31,37,47);
        if(c is Button) {
            var button=(Button)c;
            button.FlatStyle=FlatStyle.Flat;
            button.FlatAppearance.BorderColor=Color.FromArgb(92,107,129);
            if(c.Name=="emergency")button.BackColor=Color.FromArgb(150,48,60);
        }
        if(c is TabControl) {
            var pages=(TabControl)c;
            pages.DrawMode=TabDrawMode.OwnerDrawFixed;
            pages.DrawItem+=delegate(object sender,DrawItemEventArgs e) {
                var background=e.Index==pages.SelectedIndex?Color.FromArgb(53,87,133):BackColor;
                using(var brush=new SolidBrush(background))e.Graphics.FillRectangle(brush,e.Bounds);
                TextRenderer.DrawText(e.Graphics,pages.TabPages[e.Index].Text,Font,e.Bounds,ForeColor,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
                if(pages.Focused && e.Index==pages.SelectedIndex)e.DrawFocusRectangle();
            };
        }
        if(c is ListView) {
            var list=(ListView)c;
            list.OwnerDraw=true;
            list.DrawColumnHeader+=delegate(object sender,DrawListViewColumnHeaderEventArgs e){
                using(var b=new SolidBrush(Color.FromArgb(47,61,80)))e.Graphics.FillRectangle(b,e.Bounds);
                var rect=Rectangle.Inflate(e.Bounds,-6,0);
                TextRenderer.DrawText(e.Graphics,e.Header.Text,Font,rect,ForeColor,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
            };
            list.DrawItem+=delegate(object sender,DrawListViewItemEventArgs e){e.DrawDefault=true;};
            list.DrawSubItem+=delegate(object sender,DrawListViewSubItemEventArgs e){e.DrawDefault=true;};
        }
        foreach(Control child in c.Controls) PaintDark(child);
    }
    void Bind(Control c,string key) {
        c.Name=key;
        labels.Add(delegate { c.Text=T(key); c.AccessibleName=T(key); });
    }
    void MenuItem(ContextMenuStrip menu,string key,Action act) {
        var item=new ToolStripMenuItem { Name=key };
        labels.Add(delegate { item.Text=T(key); item.AccessibleName=T(key); });
        item.Click+=delegate { act(); };
        menu.Items.Add(item);
    }
    Button B(string key,Action act) {
        var b=new PanelButton { AutoSize=true,Padding=new Padding(6,2,6,2),Margin=new Padding(3) };
        actions.Add(b);
        Bind(b,key);
        if(key=="emergency"&&!SystemInformation.HighContrast) {
            b.BackColor=Color.FromArgb(170,46,54);b.ForeColor=Color.White;
        }
        b.Click+=delegate { act(); };
        return b;
    }
    CheckBox Check(string key) {
        var b=new PanelCheckBox { AutoSize=true,Margin=new Padding(8,10,4,4) };
        actions.Add(b);
        Bind(b,key);
        return b;
    }
    Label L(string key) {
        var l=new Label { AutoSize=true,Margin=new Padding(6,9,4,4) };
        Bind(l,key);
        return l;
    }
    ComboBox Choice(string key,params string[] options) {
        var combo=new ComboBox { Name=key,Width=164,DropDownStyle=ComboBoxStyle.DropDownList,Margin=new Padding(5,6,4,4) };
        labels.Add(delegate {
            int idx=Math.Max(0,combo.SelectedIndex);
            combo.AccessibleName=T(key);
            combo.Items.Clear();
            foreach(var k in options)combo.Items.Add(T(k));
            combo.SelectedIndex=idx;
        });
        return combo;
    }
    NumericUpDown Number(string key,int max,int initial) {
        var box=new NumericUpDown { Name=key,Maximum=max,Value=initial,Width=90,Margin=new Padding(5,7,4,4) };
        labels.Add(delegate { box.AccessibleName=T(key); });
        return box;
    }
    static FlowLayoutPanel Flow(params Control[] items) {
        var panel=new FlowLayoutPanel { AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Dock=DockStyle.Fill,Margin=new Padding(0),Padding=new Padding(2) };
        for(int i=0;i<items.Length;i++) {items[i].TabIndex=i;panel.Controls.Add(items[i]);}
        return panel;
    }
    TextBox Details(string key,int height) {
        var detail=new TextBox { Name=key,ReadOnly=true,Multiline=true,Height=height,Dock=DockStyle.Top,ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.FixedSingle };
        labels.Add(delegate { detail.AccessibleName=T(key); });
        return detail;
    }
    void Page(string key,Control body,params Control[] below) {
        tabs.Padding=new Point(18,6);
        var page=new TabPage {Padding=new Padding(10)};
        Bind(page,key);
        var stack=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=below.Length+1};
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        stack.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        stack.Controls.Add(body,0,0);
        for(int i=0;i<below.Length;i++) {
            below[i].TabIndex=i+1;
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.Controls.Add(below[i],0,i+1);
        }
        page.Controls.Add(stack);
        tabs.TabPages.Add(page);
    }
    ListView Grid(string key,string[] columns,int[] widths) {
        var grid=new ListView {Name=key,Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false,HeaderStyle=ColumnHeaderStyle.Nonclickable};
        for(int i=0;i<columns.Length;i++)grid.Columns.Add("",widths[i]);
        labels.Add(delegate {
            grid.AccessibleName=T(key);
            for(int i=0;i<columns.Length;i++)grid.Columns[i].Text=T(columns[i]);
        });
        return grid;
    }
    Row Selected(ListView grid) {return grid.SelectedItems.Count==0?null:grid.SelectedItems[0].Tag as Row;}
    void Populate(ListView grid,string key,string id,Func<Row,string[]> columns) {
        var keep=new HashSet<string>();
        bool updating=false;
        Action begin=delegate { if(!updating) {grid.BeginUpdate();updating=true;} };
        try {
            foreach(Row data in Rows(key)) {
                string identity=S(data,id);
                keep.Add(identity);
                var cells=columns(data);
                var item=grid.Items[identity];
                if(item==null) {
                    begin();
                    item=new ListViewItem(cells){ Name=identity };
                    grid.Items.Add(item);
                } else for(int i=0;i<cells.Length;i++) {
                    if(item.SubItems[i].Text!=cells[i]) {begin();item.SubItems[i].Text=cells[i];}
                }
                item.Tag=data;
                if(identity==requested){item.Selected=true;item.EnsureVisible();requested=null;}
            }
            for(int i=grid.Items.Count-1;i>=0;i--)if(!keep.Contains(grid.Items[i].Name)) {begin();grid.Items.RemoveAt(i);}
            if(grid.Items.Count>0 && grid.SelectedItems.Count==0)grid.Items[0].Selected=true;
        } finally {if(updating)grid.EndUpdate();}
    }
}
