namespace CuaMux.Contracts;

// The host owns field names and validation. Delegated clients receive only readable fields.
public enum SettingEffect { Live, Next, Restart }
public enum SettingKind { Toggle, Number, Choice, Multiple, Text, Directory, Library, Rules }
public sealed record SettingEdit(string Key,string Value);
// Delegable describes writes. Read-only delegation and actual per-verb eligibility
// are determined by the Manager's permission catalog.
public sealed record SettingInfo(string Key,string Group,SettingKind Kind,SettingEffect Effect,
    string Default,string Saved,string Current,string[]? Choices=null,int? Min=null,int? Max=null,string Tab="general",bool Delegable=false,
    string Category="");
public sealed record PanelSettings(int Version,SettingInfo[] Fields,string Logs,string Screenshots);
