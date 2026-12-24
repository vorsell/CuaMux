using CuaMux.Panel.Core;
using CuaMux.Contracts;
using CuaMux.Panel;

namespace CuaMux.PanelTests;

internal static class LanguageCases
{
    internal static void Run()
    {
        string root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../ManagerTests",Protocol.NewId(),"Languages"));
        Directory.CreateDirectory(Path.Combine(root,"fr-CA"));
        void Write(string file,string data)=>File.WriteAllText(Path.Combine(root,file),data);
        Write("En.json","""{"languageName":"English","a":"Hello","b":"{0} and {1}","c":"One"}""");
        Write("fr-CA/Common.json","""{"languageName":"Français","a":"Salut"}""");
        Write("fr-CA/Details.json","""{"b":"{1} et {0}","c":"Un"}""");
        var good=LanguageFiles.Load(root);
        if(good.Issues.Count!=0 || !good.Codes.SequenceEqual(["en","fr-ca"]) ||
           good.Name("fr-CA")!="Français" || good.Text("fr-ca","b")!="{1} et {0}" ||
           good.Text("de","a")!="Hello" || good.Text("xx","unknown")!="unknown")
            throw new InvalidOperationException("Language folder or fallback");
        Write("Es.json","""{"languageName":"Español","a":"","b":"{2}","new":"ec","new":"duplicated"}""");
        Write("ja.json","""{"a":"字"}""");
        Write("it.json","[");
        var partial=LanguageFiles.Load(root);
        if(partial.Text("ES","a")!="Hello" || partial.Text("es","c")!="One" ||
           partial.Text("es","b")!="{0} and {1}" || partial.Text("es","unknown")!="unknown" ||
           partial.Name("ja")!="ja" || partial.Codes.Contains("it") ||
           new[]{"duplicate key","missing languageName","missing c","invalid placeholders","extra new"}
               .Any(issue=>!partial.Issues.Any(line=>line.Contains(issue))))
            throw new InvalidOperationException("Missing or malformed fields");

        var standalone=Directory.CreateDirectory(Path.Combine(Directory.GetParent(root)!.FullName,"WithoutEnglish"));
        File.WriteAllText(Path.Combine(standalone.FullName,"Fr.json"),"""{"languageName":"Français","a":"Salut","counter":"{9}"}""");
        var single=LanguageFiles.Load(standalone.FullName);
        if(single.Text("fr","a")!="Salut" || single.Text("fr","absent")!="absent" ||
           Labels.Format(key=>single.Text("fr",key),"counter",1)!="counter" ||
           !single.Issues.Contains("en: missing reference pack"))
            throw new InvalidOperationException("Fallback without an English pack");
    }
}
