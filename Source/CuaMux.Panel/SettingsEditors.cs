using CuaMux.Contracts;
using System.Diagnostics;
using Control=System.Windows.Forms.Control;
using static CuaMux.Panel.Labels;

namespace CuaMux.Panel;

internal sealed partial class MainWindow
{
    private static int RowHeight(SettingInfo field)=>field.Kind is SettingKind.Directory or
        SettingKind.Library or SettingKind.Multiple?112:72;
    private string Option(SettingInfo field,string value)=>field.Kind switch
    {
        SettingKind.Choice when field.Key=="gui.language"=>Labels.Name(value),
        SettingKind.Choice or SettingKind.Toggle=>T("value."+value),
        SettingKind.Rules=>Labels.Format(T,"ruleCount",ReadRules(value).Count),
        SettingKind.Multiple=>string.Join(" / ",value.Split(',').Select(v=>T("ability."+v))),
        _=>string.IsNullOrEmpty(value)?T("noPath"):value
    };

    // One table per group keeps the accessible tree small even with every section open.
    // Each field has a title and description. Paths and multi-selects get a full-width third row.
    private const int SoundRowHeight=54;
    private TableLayoutPanel SoundRow()
    {
        var row=d.Row(-1,-1,-1,-1);
        row.Name="SoundPreviews";
        string[] ids=["notification","emergencyStop","resume","warning"];
        for(int i=0;i<ids.Length;i++)
        {
            string id=ids[i],key="preview."+id;
            var play=d.Button(key,T(key),()=>Send(new(PanelAction.PreviewSound,Id:id)));
            play.Symbol=Symbol.Play;
            play.Dock=DockStyle.Fill;
            play.Margin=new(i==0?0:d.U(4),d.U(8),i==ids.Length-1?0:d.U(4),d.U(8));
            play.AccessibleName=T("previewSound")+" "+T(key);
            hints.SetToolTip(play,play.AccessibleName);
            row.Controls.Add(play,i,0);
        }
        return row;
    }

    private TableLayoutPanel GroupEditors(string group,SettingInfo[] fields,int[] heights)
    {
        var body=d.Row(-100,0);
        body.Name="fields."+group;
        body.SuspendLayout();
        body.RowStyles.Clear();
        bool preview=group=="feedback";
        body.RowCount=fields.Length*2+heights.Count(h=>h>72)+(preview?1:0);
        if(preview)
        {
            var row=SoundRow();
            body.RowStyles.Add(new(SizeType.Absolute,d.U(SoundRowHeight)));
            body.Controls.Add(row,0,0);
            body.SetColumnSpan(row,2);
        }
        for(int i=0;i<fields.Length;i++)
        {
            bool stacked=heights[i]>72;
            int row=body.RowStyles.Count;
            int title=d.U(35),details=stacked?d.U(65):d.U(heights[i]);
            body.RowStyles.Add(new(SizeType.Absolute,title));
            body.RowStyles.Add(new(SizeType.Absolute,details-title));
            if(stacked) body.RowStyles.Add(new(SizeType.Absolute,d.U(heights[i])-details));
            AddEditor(body,fields[i],row,stacked);
        }
        body.ResumeLayout(false);
        return body;
    }

    private void AddEditor(TableLayoutPanel body,SettingInfo field,int row,bool stacked)
    {
        string key=field.Key,name=T("opt."+key);
        var editor=Input(field,"setting."+key,name);
        string suffix=field.Effect==SettingEffect.Restart?"    ·  "+T("restartOnly"):
            field.Effect==SettingEffect.Next?"    ·  "+T("nextUse"):"";
        var title=d.Label("title."+key,name+suffix,d.Strong);
        title.TextAlign=ContentAlignment.BottomLeft;
        var line=d.Label("details."+key,"",d.Small,d.Hint);
        line.TextAlign=ContentAlignment.TopLeft;
        line.Padding=new(0,d.U(3),0,0);
        body.Controls.Add(title,0,row);
        body.Controls.Add(line,0,row+1);
        if(stacked)
        {
            body.Controls.Add(editor,0,row+2);
            body.SetColumnSpan(title,2);
            body.SetColumnSpan(line,2);
            body.SetColumnSpan(editor,2);
        }
        else
        {
            editor.Anchor=AnchorStyles.Right;
            editor.Margin=new(d.U(8),0,0,0);
            body.Controls.Add(editor,1,row);
            body.SetRowSpan(editor,2);
        }
        string description=T("desc."+key),current=T("currentValue")+Option(field,field.Current);
        string tooltip=description+"\n"+current+"\n"+T("savedValue")+Option(field,field.Saved)+
            "\n"+T("defaultValue")+Option(field,field.Default)+"\n"+key;
        if(field.Min!=null) tooltip+=$"   ({field.Min} – {field.Max})";
        hints.SetToolTip(title,tooltip);
        hints.SetToolTip(line,tooltip);
        describe[key]=()=>
        {
            bool valid=draft.Valid(field);
            title.ForeColor=!valid?d.Danger:draft.Edited(field)?d.Selected:d.Ink;
            line.ForeColor=!valid?d.Danger:draft.Value(field)!=field.Current?d.Accent:d.Hint;
            line.Text=valid?current+"   ·   "+description:
                field.Min!=null?$"{field.Min} – {field.Max}":T(key=="emergencyStop.hotkey"?"keyError":"valueRequired");
        };
    }

    private bool customInitialized;
    private Control Input(SettingInfo field,string id,string name)
    {
        string value=draft.Value(field);
        void Edit(string next)
        {
            if(field.Key=="input.frameMode" && next=="custom" && !customInitialized)
            {
                customInitialized=true;
                var flags=draft.Fields.Where(x=>x.Key.StartsWith("input.requireFrame.")).ToArray();
                if(field.Saved!="custom" && field.Current!="custom" &&
                    !flags.Any(x=>draft.Edited(x) || x.Saved=="true" || x.Current=="true"))
                    foreach(var flag in flags) draft.Set(flag,draft.Value(field)=="strict"?"true":"false");
                BeginInvoke(BuildGroups);
            }
            draft.Set(field,next);
            UpdateDraft();
        }
        if(field.Kind==SettingKind.Rules)
        {
            var button=d.Button(id,T("editRules"),()=>EditRules(field,Edit),width:184);
            button.AccessibleName=name;
            return button;
        }
        if(field.Kind==SettingKind.Choice)
        {
            bool language=field.Key=="gui.language";
            var choices=language?Labels.Menu(value):field.Choices!;
            var combo=d.Combo(id,Language=="zh"?184:200,choices.Select(x=>Option(field,x)).ToArray(),
                language?Labels.Index(choices,value):Array.IndexOf(choices,value),i=>Edit(choices[i]));
            combo.AccessibleName=name;
            return combo;
        }
        if(field.Kind==SettingKind.Toggle)
        {
            var toggle=new PanelCheckBox{Name=id,AccessibleName=name,AutoSize=true,ForeColor=d.Ink,Font=d.ButtonFont,
                Checked=value=="true",Text=Option(field,value),Margin=new(d.U(8),0,d.U(4),0)};
            toggle.CheckedChanged+=(_,_)=>{
                string next=toggle.Checked?"true":"false";
                toggle.Text=Option(field,next);
                Edit(next);
            };
            if(field.Key.StartsWith("input.requireFrame."))
            {
                var row=d.Row(86,86,94);
                row.Size=new(d.U(266),d.U(60));
                row.Dock=DockStyle.None;
                row.Controls.Add(d.Label("loose."+id,T("value.loose")+"  –",d.Small,d.Hint));
                row.Controls.Add(d.Label("strict."+id,T("value.strict")+"  ✓",d.Small,d.Hint));
                toggle.Anchor=AnchorStyles.Left;
                toggle.Text=T("value.custom");
                toggle.CheckedChanged+=(_,_)=>{toggle.Text=T("value.custom");customInitialized=true;};
                row.Controls.Add(toggle);
                return row;
            }
            return toggle;
        }
        if(field.Kind==SettingKind.Multiple)
        {
            var choices=field.Choices!;
            var row=d.Row(choices.Select(_=>-1).ToArray());
            row.Name=id;
            row.AccessibleName=name;
            var checks=new List<CheckBox>();
            foreach(var item in choices)
            {
                var box=new PanelCheckBox {Name=id+"."+item,Text=T("ability."+item),Dock=DockStyle.Fill,Font=d.Normal,
                    ForeColor=d.Ink,Checked=value.Split(',').Contains(item)};
                box.CheckedChanged+=(_,_)=>Edit(string.Join(",",choices.Where((_,i)=>checks[i].Checked)));
                checks.Add(box);
                row.Controls.Add(box);
            }
            return row;
        }

        var text=new TextBox {Name=id,AccessibleName=name,Text=value,BorderStyle=BorderStyle.None,
            Font=d.Normal,BackColor=d.Card,ForeColor=d.Ink,Dock=DockStyle.Top,
            MaxLength=field.Kind==SettingKind.Number?10:field.Kind==SettingKind.Text?64:1024};
        text.TextChanged+=(_,_)=>Edit(text.Text);
        var input=TextField(text,field.Kind==SettingKind.Number?118:178);
        if(field.Kind==SettingKind.Number)
        {
            text.TextAlign=HorizontalAlignment.Center;
            hints.SetToolTip(text,$"{field.Min} – {field.Max}");
            return input;
        }
        if(field.Key=="emergencyStop.hotkey")
        {
            var record=B("recordHotkey",()=>ToggleCapture(text,buttons["recordHotkey"]),width:40);
            IconButton(record,Symbol.Keyboard);
            record.LostFocus+=(_,_)=>CancelCapture();
            hints.SetToolTip(record,T("recordHelp"));
            return ActionBar(input,record);
        }
        var path=d.Row(-100,0);
        input.Dock=DockStyle.Top;
        path.Controls.Add(input,0,0);
        var choose=d.Button("browse."+field.Key,T("browse"),()=>Browse(text,field.Kind));
        if(field.Kind==SettingKind.Library) path.Controls.Add(ActionBar(choose),1,0);
        else
        {
            string effective=field.Key=="logsDirectory"?draft.View!.Logs:draft.View!.Screenshots;
            var open=d.Button("open."+field.Key,T("openDirectory"),()=>OpenDirectory(effective));
            open.Enabled=Path.IsPathFullyQualified(effective);
            hints.SetToolTip(open,effective);
            path.Controls.Add(ActionBar(choose,open),1,0);
        }
        return path;
    }

    private void Browse(TextBox target,SettingKind kind)
    {
        if(kind==SettingKind.Library)
        {
            using var dialog=new OpenFileDialog{Filter="DLL (*.dll)|*.dll",RestoreDirectory=true};
            if(dialog.ShowDialog(this)==DialogResult.OK && !target.IsDisposed) target.Text=dialog.FileName;
        }
        else
        {
            using var dialog=new FolderBrowserDialog{UseDescriptionForTitle=true,Description=target.AccessibleName??T("browse")};
            if(dialog.ShowDialog(this)==DialogResult.OK && !target.IsDisposed) target.Text=dialog.SelectedPath;
        }
    }

    private void OpenDirectory(string path)
    {
        try
        {
            // Only the effective directory from the Manager, never arbitrary text from a draft.
            var directory=Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(directory.FullName){UseShellExecute=true,Verb="open"})?.Dispose();
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or
            System.ComponentModel.Win32Exception or NotSupportedException)
        {
            feedback.ForeColor=d.Danger;feedback.Text=T("openFailed");
        }
    }
}
