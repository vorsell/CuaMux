using CuaMux.Panel;

namespace CuaMux.PanelTests;

// Runs against WinForms' actual accessible setter without displaying a window.
internal static class RuleCellCases
{
    internal static void Run()
    {
        Check("继承","人工审核","人工审核");
        Check("Inherit","Review","Review");
        Check("Duplicate","Duplicate","Duplicate · dialog");
        Console.WriteLine("PASS localized rule editor: accessible write, invalid input, duplicate translations, stable mode IDs");
    }

    private static void Check(string inherited,string review,string caption)
    {
        using var table=new DataGridView{AllowUserToAddRows=false,BindingContext=new BindingContext()};
        var errors=new List<string>();
        table.DataError+=(_,e)=>{errors.Add(e.Context+" "+e.Exception?.Message);e.ThrowException=false;};
        table.Columns.Add(MainWindow.RuleColumn(["inherit","dialog"],k=>k=="inherit"?inherited:review));
        int i=table.Rows.Add("inherit");
        var cell=table[0,i];
        void Expect(string id)
        {
            if(errors.Count!=0 || !Equals(cell.Value,id))
                throw new InvalidOperationException($"Expected {id}, got {cell.Value}. {string.Join(", ",errors)}");
        }
        Expect("inherit");
        cell.AccessibilityObject.Value=caption;
        Expect("dialog");
        cell.AccessibilityObject.Value="unknown-mode";
        Expect("dialog");
        cell.AccessibilityObject.Value="inherit";
        Expect("inherit");
        if(inherited==review)
        {
            cell.AccessibilityObject.Value=inherited;
            Expect("inherit");
        }
    }
}
