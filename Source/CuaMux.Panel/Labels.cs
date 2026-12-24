using CuaMux.Panel.Core;
namespace CuaMux.Panel;

internal static class Labels
{
    private static readonly LanguageCatalog catalog=LanguageFiles.Load(Path.Combine(AppContext.BaseDirectory,"Languages"));
    internal static IEnumerable<string> ResourceKeys(string code)=>catalog.Keys(code);
    internal static string Language="zh";
    internal static string Text(string key)=>catalog.Text(Language,key);
    internal static string Name(string code)=>catalog.Name(code);
    // A damaged reference pack must not take down the panel or tray.
    internal static string Format(Func<string,string> text,string key,params object[] args)
    {
        try {return string.Format(text(key),args);}
        catch(FormatException) {return key;}
    }
    internal static int Index(string[] options,string code)=>Array.FindIndex(options,
        id=>string.Equals(id,code,StringComparison.OrdinalIgnoreCase));
    internal static string[] Menu(string preferred)
    {
        var ids=catalog.Codes;
        return Index(ids,preferred)>=0?ids:[..ids,preferred];
    }
}
