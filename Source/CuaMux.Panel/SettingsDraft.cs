using CuaMux.Contracts;
using System.Globalization;

namespace CuaMux.Panel;

// A save and an apply are independent. Keep the draft across page, DPI, language
// and theme changes, but never turn unrelated runtime differences into edits.
internal sealed class SettingsDraft
{
    private readonly Dictionary<string,string> edits=[];
    public PanelSettings? View { get; private set; }
    public SettingInfo[] Fields=>View?.Fields??[];
    public bool Edited(SettingInfo field)=>edits.ContainsKey(field.Key);
    public string Value(SettingInfo field)=>edits.GetValueOrDefault(field.Key,field.Saved);
    public void Read(PanelSettings view)
    {
        View=view;
        foreach(var field in view.Fields)
            if(Edited(field)) Set(field,Value(field));
    }
    public void Clear()=>edits.Clear();
    public void Set(SettingInfo field,string value)
    {
        if(field.Kind==SettingKind.Number && int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int n))
            value=n.ToString(CultureInfo.InvariantCulture);
        if(value==field.Saved && (value==field.Current || field.Effect==SettingEffect.Restart))
            edits.Remove(field.Key);
        else edits[field.Key]=value;
    }
    public void Reset(string group)
    {
        foreach(var field in Fields.Where(f=>f.Group==group)) Set(field,field.Default);
    }
    public bool Valid(SettingInfo f)
    {
        string value=Value(f);
        if(value.Length>1024 || value.Any(char.IsControl)) return false;
        if(f.Key=="emergencyStop.hotkey")
        {
            if(value.Length>64) return false;
            try { StopKey.Parse(value);return true; }
            catch(ProtocolException) {return false;}
        }
        if(f.Kind==SettingKind.Library) return true;
        if(string.IsNullOrWhiteSpace(value)) return false;
        return f.Kind!=SettingKind.Number ||
            int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out var n) && n>=f.Min && n<=f.Max;
    }
    public SettingEdit[] Changes(bool save)=>Fields.Where(f=>Edited(f) &&
        (save?Value(f)!=f.Saved:f.Effect!=SettingEffect.Restart && Value(f)!=f.Current))
        .Select(f=>new SettingEdit(f.Key,Value(f))).ToArray();
}
