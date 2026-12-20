namespace CuaMux.Contracts;

// Only sent on the authenticated panel channel. The host owns field names and validation.
public enum SettingEffect { Live, Next, Restart }
public enum SettingKind { Toggle, Number, Choice, Multiple, Text, Directory, Library }
public sealed record SettingEdit(string Key,string Value);
public sealed record SettingInfo(string Key,string Group,SettingKind Kind,SettingEffect Effect,
    string Default,string Saved,string Current,string[]? Choices=null,int? Min=null,int? Max=null);
public sealed record PanelSettings(int Version,SettingInfo[] Fields,string Logs,string Screenshots);
