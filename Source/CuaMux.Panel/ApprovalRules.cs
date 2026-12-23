using CuaMux.Contracts;
using System.Text.Json;
using System.ComponentModel;

namespace CuaMux.Panel;

internal sealed partial class MainWindow
{
    private static Dictionary<string,string> ReadRules(string value)=>
        JsonSerializer.Deserialize<Dictionary<string,string>>(value)??[];

    internal static (string Action,string Before,string After)[] RuleChanges(string before,string after)
    {
        var old=ReadRules(before);
        var next=ReadRules(after);
        return old.Keys.Union(next.Keys).Order(StringComparer.Ordinal)
            .Select(k=>(Action:k,Before:old.GetValueOrDefault(k,"inherit"),After:next.GetValueOrDefault(k,"inherit")))
            .Where(row=>row.Before!=row.After).ToArray();
    }

    private bool ReviewRules(SettingEdit[] edits,bool save)
    {
        var edit=edits.FirstOrDefault(e=>e.Key=="operationRules");
        var mode=edits.FirstOrDefault(e=>e.Key=="requests.operation");
        if(edit==null && mode==null) return true;
        var start=draft.Fields.Single(f=>f.Key=="operationRules");
        string before=save?start.Saved:start.Current;
        var rows=RuleChanges(before,edit?.Value??before);
        if(rows.Length==0 && mode==null) return true;
        using var dialog=Dialog("rulePreview",398,680);
        var body=d.Stack(54,-100,46);
        dialog.Controls.Add(body);
        body.Controls.Add(d.Label("RuleEffect",T(save?"saveSettingsHint":"applySettingsHint"),d.Small));
        var list=ImpactList("RuleImpact","rulePreview");
        if(mode!=null)
        {
            var field=draft.Fields.Single(f=>f.Key==mode.Key);
            list.Items.Add(T("opt."+mode.Key)+"   "+T("value."+(save?field.Saved:field.Current))+" → "+T("value."+mode.Value));
        }
        foreach(var row in rows)
            list.Items.Add(T("rule."+row.Action)+" · "+row.Action+"   "+T("value."+row.Before)+" → "+T("value."+row.After));
        body.Controls.Add(list);
        body.Controls.Add(Actions(dialog,out _));
        dialog.Shown+=(_,_)=>((Button)dialog.CancelButton!).Focus();
        return dialog.ShowDialog(this)==DialogResult.OK && !ending;
    }

    private sealed record RuleMode(string Id,string Text);

    // WinForms formats accessibility input *before* calling ParseFormattedValue
    // and SetValue. Resolve captions here so an unknown label cannot clear a rule.
    private sealed class RuleCell : DataGridViewComboBoxCell
    {
        protected override object? GetFormattedValue(object? value,int rowIndex,ref DataGridViewCellStyle cellStyle,
            TypeConverter? valueTypeConverter,TypeConverter? formattedValueTypeConverter,DataGridViewDataErrorContexts context)
        {
            if(rowIndex>=0 && DataSource is RuleMode[] choices && value is string text &&
                !choices.Any(c=>c.Id==text))
                value=choices.FirstOrDefault(c=>c.Text==text)?.Id??GetValue(rowIndex);
            return base.GetFormattedValue(value,rowIndex,ref cellStyle,valueTypeConverter,formattedValueTypeConverter,context);
        }
    }

    internal static DataGridViewComboBoxColumn RuleColumn(string[] modes,Func<string,string> label)
    {
        var choices=modes.Select(id=>new RuleMode(id,label(id))).ToArray();
        // The grid parses by displayed text. Distinguish identical translations.
        if(choices.Select(x=>x.Text).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=modes.Length ||
            choices.Any(c=>modes.Contains(c.Text) && c.Id!=c.Text))
            choices=choices.Select(c=>c with {Text=c.Text+" · "+c.Id}).ToArray();
        return new DataGridViewComboBoxColumn{CellTemplate=new RuleCell(),Name="mode",
            DataSource=choices,DisplayMember="Text",ValueMember="Id",FlatStyle=FlatStyle.Flat};
    }

    private void EditRules(SettingInfo field,Action<string> edit)
    {
        var selected=ReadRules(draft.Value(field));
        string[] modes=["inherit",..draft.Fields.Single(x=>x.Key=="requests.operation").Choices!];
        using var dialog=Dialog("editRules",512,650);
        var body=d.Stack(56,-100,46);
        dialog.Controls.Add(body);
        body.Controls.Add(d.Label("RuleHint",T("ruleHint"),d.Small,d.Hint));
        var table=Matrix("RuleTable");
        table.Columns.Add(new DataGridViewTextBoxColumn{Name="action",HeaderText=T("ruleAction"),ReadOnly=true,
            AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill});
        var columnMode=RuleColumn(modes,key=>T("value."+key));
        columnMode.HeaderText=T("opt.requests.operation");
        columnMode.Width=d.U(200);
        table.Columns.Add(columnMode);
        foreach(DataGridViewColumn column in table.Columns) column.SortMode=DataGridViewColumnSortMode.NotSortable;
        foreach(var key in field.Choices!)
        {
            string title=T("rule."+key);
            int index=Array.IndexOf(modes,selected.GetValueOrDefault(key,"inherit"));
            var row=table.Rows[table.Rows.Add(title+"   ·   "+key,modes[Math.Max(0,index)])];
            row.Tag=key;
            if(key is "windows" or "input" or "observe" or "management") row.DefaultCellStyle.Font=d.Strong;
        }
        body.Controls.Add(table);
        body.Controls.Add(Actions(dialog,out _));
        if(dialog.ShowDialog(this)!=DialogResult.OK || ending || !table.EndEdit()) return;
        var result=new Dictionary<string,string>();
        foreach(DataGridViewRow row in table.Rows)
        {
            int index=Array.IndexOf(modes,(string?)row.Cells["mode"].Value);
            if(index<0) {feedback.Text=T("badCombination");return;}
            if(index>0) result.Add((string)row.Tag!,modes[index]);
        }
        edit(JsonSerializer.Serialize(result));
    }
}
