using System;
using System.IO;
using System.Linq;
using CuaMux.Panel.Core;

namespace CuaMux.Panel;

// Enumerate only the host's language directory. A preference never becomes a file name.
public static class LanguageFiles
{
    private static LanguagePart ReadPart(FileInfo file)
    {
        try
        {
            if(file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length>1024*1024)
                return new(file.Name,null,"link or oversized file");
            return new(file.Name,File.ReadAllText(file.FullName));
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        { return new(file.Name,null,ex.Message); }
    }

    public static LanguageCatalog Load(string root)
    {
        var packs=new System.Collections.Generic.List<LanguagePack>();
        try
        {
            var directory=new DirectoryInfo(root);
            // A pack is either <id>.json or <id>/*.json. Never descend through directory links.
            foreach(var file in directory.GetFiles("*.json").OrderBy(f=>f.Name,StringComparer.Ordinal))
                packs.Add(new(Path.GetFileNameWithoutExtension(file.Name),new[]{file}.Select(ReadPart)));
            foreach(var dir in directory.GetDirectories().OrderBy(d=>d.Name,StringComparer.Ordinal))
            {
                if(dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                try {packs.Add(new(dir.Name,dir.GetFiles("*.json").OrderBy(f=>f.Name,StringComparer.Ordinal).Select(ReadPart)));}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException)
                {packs.Add(new(dir.Name,[],e.GetType().Name));}
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {packs.Add(new("Languages",[],e.GetType().Name));}
        return LanguageCatalog.Parse(packs);
    }
}
