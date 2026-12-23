using CuaMux.Panel;
using System.Reflection;
using System.Runtime.InteropServices;

namespace CuaMux.PanelTests;

// An opt-in control test. No global input, modifier changes, running Manager or real permissions.
internal static class ActorGrid
{
    [DllImport("user32.dll",EntryPoint="SendMessageW")]
    private static extern nint Send(nint window,int message,nint wParam,nint lParam);

    private sealed class Fixture : Form
    {
        protected override bool ShowWithoutActivation=>true;
    }

    public static void Run()
    {
        using var style=new Design(96,"light");
        using var form=new Fixture {ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,
            Location=new(-30000,-30000),ClientSize=new(800,290)};
        var grant=new Button { Name="grant",Text="Grant",Dock=DockStyle.Top,TabIndex=0 };
        var table=new Grid(style,"ActorList",("identity",30),("access",36),("scope",20),("left",14)) {TabIndex=1};
        form.Controls.Add(table);
        form.Controls.Add(grant);
        table.SelectionChanged+=(_,_)=>grant.Enabled=table.Key=="B";
        form.Show();
        table.LoadRows([("A",["First","Runtime","Global","-"]),("B",["Second","-","-","-"])]);
        void Click(int row,int column)
        {
            form.ActiveControl=table;
            var r=table.GetCellDisplayRectangle(column,row,true);
            if(r.IsEmpty) throw new InvalidOperationException("No test cell");
            var point=(r.Left+r.Width/2)|((r.Top+r.Height/2)<<16);
            Send(table.Handle,0x201,1,point);
            Send(table.Handle,0x202,0,point);
            if(table.CurrentCell?.RowIndex!=row || table.CurrentCell.ColumnIndex!=column)
                throw new InvalidOperationException("Mouse did not select requested cell");
        }

        // Exercise WinForms' own key handlers with explicit modifiers. Posted WM_KEYDOWN
        // alone cannot represent Shift+Tab, and the user's keyboard must not be changed.
        bool Key(string name,object data)=>(bool)typeof(DataGridView)
            .GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(table,[data])!;
        foreach(bool down in new[]{false,true})
        foreach(int col in new[]{0,2})
        foreach(bool ctrl in new[]{false,true})
        {
            Click(down?0:1,col);
            if(down) Key("ProcessDataGridViewKey",new KeyEventArgs(Keys.Down));
            if(table.Key!="B" || table.CurrentCell?.ColumnIndex!=col || !grant.Enabled)
                throw new InvalidOperationException("Starting cell changed");
            bool handled=Key("ProcessDialogKey",Keys.Shift|Keys.Tab|(ctrl?Keys.Control:Keys.None));
            string expected=ctrl || col>0 ? "B":"A";
            int target=ctrl ? col : col==0?3:col-1;
            Console.WriteLine($"OBSERVED {(down?"Down":"Click")} B:{col+1} {(ctrl?"Ctrl+":"")}Shift+Tab -> {table.Key}:{table.CurrentCell?.ColumnIndex+1} grant={grant.Enabled} active={form.ActiveControl?.Name}");
            if(!handled || table.Key!=expected || table.CurrentCell?.ColumnIndex!=target ||
               grant.Enabled!=(expected=="B") || form.ActiveControl!=(ctrl?(Control)grant:table))
                throw new InvalidOperationException("Unexpected reverse traversal");
        }
        Console.WriteLine("PASS 8 combinations of starting column, row selection and reverse traversal");
    }
}
