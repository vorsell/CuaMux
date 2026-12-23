using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using CuaMux.Contracts;

namespace CuaMux.Panel;

// Shared with Test-Languages.ps1. Never use a preference to construct a file name.
public sealed class LanguageCatalog
{
    private readonly Dictionary<string,Dictionary<string,string>> packs=new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> issues=new();
    public IReadOnlyList<string> Issues=>issues;
    public string[] Codes=>packs.Keys.OrderBy(k=>k switch {"zh"=>0,"en"=>1,_=>2})
        .ThenBy(k=>k,StringComparer.Ordinal).ToArray();
    internal IEnumerable<string> Keys(string id)=>packs.TryGetValue(id,out var pack)?pack.Keys:Array.Empty<string>();
    public string Name(string id)=>packs.GetValueOrDefault(id)?.GetValueOrDefault("languageName")??id;
    public string Text(string id,string key)=>packs.GetValueOrDefault(id)?.GetValueOrDefault(key)
        ??packs.GetValueOrDefault("en")?.GetValueOrDefault(key)??key;

    public static LanguageCatalog Load(string root)
    {
        var catalog=new LanguageCatalog();
        try
        {
            var directory=new DirectoryInfo(root);
            // A pack is either <id>.json or <id>/*.json. Never descend through directory links.
            foreach(var file in directory.GetFiles("*.json").OrderBy(f=>f.Name,StringComparer.Ordinal))
                catalog.Read(Path.GetFileNameWithoutExtension(file.Name),[file]);
            foreach(var dir in directory.GetDirectories().OrderBy(d=>d.Name,StringComparer.Ordinal))
            {
                if(dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                try {catalog.Read(dir.Name,dir.GetFiles("*.json").OrderBy(f=>f.Name,StringComparer.Ordinal).ToArray());}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException)
                {catalog.issues.Add($"{dir.Name}: {e.GetType().Name}");}
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {catalog.issues.Add($"Languages: {e.GetType().Name}");}
        catalog.Check();
        return catalog;
    }

    private void Read(string id,FileInfo[] files)
    {
        id=id.ToLowerInvariant();
        if(!LanguageId.Valid(id)) {issues.Add($"{id}: invalid language ID");return;}
        if(packs.ContainsKey(id)) {issues.Add($"{id}: duplicate language ID");return;}
        var entries=new Dictionary<string,string>(StringComparer.Ordinal);
        var seen=new HashSet<string>(StringComparer.Ordinal);
        bool loaded=false;
        foreach(var file in files)
        {
            try
            {
                if(file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length>1024*1024)
                {issues.Add($"{id}/{file.Name}: link or oversized file");continue;}
                using var json=JsonDocument.Parse(File.ReadAllText(file.FullName));
                if(json.RootElement.ValueKind!=JsonValueKind.Object)
                {issues.Add($"{id}/{file.Name}: expected a JSON object");continue;}
                loaded=true;
                foreach(var item in json.RootElement.EnumerateObject())
                {
                    string key=item.Name;
                    if(!seen.Add(key)) {issues.Add($"{id}: duplicate key {key}");continue;}
                    string? value=item.Value.ValueKind==JsonValueKind.String?item.Value.GetString():null;
                    if(string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(value) ||
                        key=="languageName" && (value.Length>64 || value.Any(char.IsControl)))
                    {issues.Add($"{id}: invalid key or empty value {key}");continue;}
                    entries.Add(key,value);
                }
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException)
            {issues.Add($"{id}/{file.Name}: {e.Message}");}
        }
        if(!loaded) {issues.Add($"{id}: no valid JSON files");return;}
        if(!entries.ContainsKey("languageName")) issues.Add($"{id}: missing languageName");
        packs.Add(id,entries);
    }

    // UI strings currently use simple positional slots. Reordering is allowed.
    private static string? Slots(string text)
    {
        var tokens=Regex.Matches(text,@"\{[0-9]+\}").Select(m=>m.Value).ToArray();
        return text.Count(c=>c=='{' || c=='}')!=tokens.Length*2 ? null :
            string.Join(",",tokens.OrderBy(t=>t,StringComparer.Ordinal));
    }

    private void Check()
    {
        if(!packs.TryGetValue("en",out var english))
        {
            issues.Add("en: missing reference pack");
            english=new();
        }
        foreach(var (id,pack) in packs)
        {
            foreach(var key in english.Keys.Except(pack.Keys).Where(k=>k!="languageName"))
                issues.Add($"{id}: missing {key}");
            foreach(var (key,value) in pack.ToArray())
            {
                if(key=="languageName") continue;
                var slots=Slots(value);
                if(!english.TryGetValue(key,out var reference))
                    issues.Add($"{id}: extra {key}");
                if(slots==null || reference!=null && slots!=Slots(reference))
                {
                    issues.Add($"{id}: invalid placeholders {key}");
                    pack.Remove(key);
                }
            }
        }
    }
}
