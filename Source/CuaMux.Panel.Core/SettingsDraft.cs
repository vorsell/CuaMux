using CuaMux.Contracts;
using System.Globalization;

namespace CuaMux.Panel.Core;

// A save and an apply are independent. Keep the draft across page, DPI, language
// and theme changes, but never turn unrelated runtime differences into edits.
public sealed class SettingsDraft
{
    private readonly Dictionary<string,string> edits=[];
    private readonly HashSet<string> conflicts=[];
    private readonly Dictionary<string,string> localPreferences=[];
    public void ExpectPreference(string key,string value)
    {
        if(edits.ContainsKey(key)) localPreferences[key]=value;
    }
    public void CancelPreference(string key,string value)
    {
        if(localPreferences.GetValueOrDefault(key)==value) localPreferences.Remove(key);
    }
    public bool Conflict(SettingInfo field)=>conflicts.Contains(field.Key);
    public PanelSettings? View { get; private set; }
    public SettingInfo[] Fields=>View?.Fields??[];
    public bool Edited(SettingInfo field)=>edits.ContainsKey(field.Key);
    public string Value(SettingInfo field)=>edits.GetValueOrDefault(field.Key,field.Saved);
    public void Read(PanelSettings view)
    {
        var previous=Fields.ToDictionary(f=>f.Key);
        View=view;
        foreach(var field in view.Fields.Where(Edited))
        {
            var value=Value(field);
            if(previous.TryGetValue(field.Key,out var old))
            {
                // A sidebar change updates the runtime only. Keep a separate draft,
                // and still detect a conflicting file change in the same update.
                bool live=field.Effect!=SettingEffect.Restart && old.Current!=field.Current;
                bool local=live && localPreferences.Remove(field.Key,out var expected) && expected==field.Current;
                if(old.Saved!=field.Saved && field.Saved!=value || live && !local && field.Current!=value)
                    conflicts.Add(field.Key);
            }
            Normalize(field,value);
        }
    }
    public void Clear(string? tab=null)
    {
        foreach(var field in Fields.Where(x=>tab==null || x.Tab==tab))
        {
            edits.Remove(field.Key);
            localPreferences.Remove(field.Key);
            conflicts.Remove(field.Key);
        }
    }
    public void Set(SettingInfo field,string value)
    {
        conflicts.Remove(field.Key);
        Normalize(field,value);
    }
    private void Normalize(SettingInfo field,string value)
    {
        if(field.Kind==SettingKind.Number && int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int n))
            value=n.ToString(CultureInfo.InvariantCulture);
        if(value==field.Saved && (value==field.Current || field.Effect==SettingEffect.Restart))
        {
            conflicts.Remove(field.Key);
            localPreferences.Remove(field.Key);
            edits.Remove(field.Key);
        }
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
    // Evaluate only the page being submitted against the correct baseline. A bad
    // draft on another page must not disable Apply or Save here.
    public SettingInfo? Issue(string tab,bool save)
    {
        var page=Fields.Where(f=>f.Tab==tab).ToArray();
        var edits=page.Where(f=>Edited(f) && (save || f.Effect!=SettingEffect.Restart)).ToArray();
        var first=edits.FirstOrDefault(f=>Conflict(f) || !Valid(f));
        if(first!=null || edits.Length==0) return first;
        string Next(SettingInfo f)=>edits.Contains(f)?Value(f):save?f.Saved:f.Current;
        SettingInfo? Check(string smaller,string larger,bool set=false)
        {
            var a=page.FirstOrDefault(f=>f.Key==smaller);
            var b=page.FirstOrDefault(f=>f.Key==larger);
            if(a==null || b==null || !edits.Contains(a) && !edits.Contains(b)) return null;
            bool invalid=set?Next(a).Split(',').Except(Next(b).Split(',')).Any():
                int.TryParse(Next(a),out int low) && int.TryParse(Next(b),out int high) && low>high;
            return invalid?(edits.Contains(a)?a:b):null;
        }
        return Check("elevation.grant.defaultDurationSeconds","elevation.grant.maxSeconds") ??
            Check("elevation.grant.defaultMaxOperations","elevation.grant.maxOperations") ??
            Check("elevation.grant.defaultAbilities","elevation.grant.allowedAbilities",true) ??
            Check("audit.maxFileMiB","audit.maxTotalMiB");
    }
    public SettingEdit[] Changes(bool save,string? tab=null)=>Fields.Where(f=>(tab==null || f.Tab==tab) && Edited(f) &&
        (save?Value(f)!=f.Saved:f.Effect!=SettingEffect.Restart && Value(f)!=f.Current))
        .Select(f=>new SettingEdit(f.Key,Value(f))).ToArray();
}
