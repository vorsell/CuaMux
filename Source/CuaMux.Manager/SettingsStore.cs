using System.Text.Json;
using System.Text.Json.Nodes;
using CuaMux.Contracts;

namespace CuaMux.Manager;

public static class StoragePaths
{
    internal static void Check(string path)
    {
        Protocol.Require(!string.IsNullOrWhiteSpace(path) && path.Length<=1024 && !path.Any(char.IsControl) &&
            path.IndexOfAny(['"','*','?','<','>','|'])<0 && (!Path.IsPathRooted(path) || Path.IsPathFullyQualified(path)) &&
            path.IndexOf(':',Path.GetPathRoot(path)?.Length??0)<0,"INVALID_PATH");
        try { _=Path.GetFullPath(path,AppContext.BaseDirectory); }
        catch(Exception e) when(e is ArgumentException or NotSupportedException or PathTooLongException)
        { throw new ProtocolException("INVALID_PATH"); }
    }
    public static string Resolve(string root,string path)
    {
        Check(path);
        return Path.GetFullPath(path,root);
    }
}

// Only the standard host writes this file. A partial JSON document inherits code defaults.
public sealed class SettingsStore(string root,string endpoint,Func<IOException,bool>? transient=null,
    Action<Settings>? validateHost=null)
{
    public string Root { get; }=Path.GetFullPath(root);
    public string FilePath=>Path.Combine(Root,"Config","Manager.local.json");
    public string Logs(Settings settings)=>Path.Combine(StoragePaths.Resolve(Root,settings.LogsDirectory),endpoint);
    public string Screenshots(Settings settings)=>StoragePaths.Resolve(Root,settings.ScreenshotsDirectory);
    public Settings Load()
    {
        var options=Settings.Load(FilePath);
        validateHost?.Invoke(options);
        return options;
    }

    internal static string Document(Settings settings,bool example=false)
    {
        settings.Validate();
        var values=SettingsPolicy.Object(settings);
        if(!example) RemoveDefaults(values,SettingsPolicy.Object(new()));
        else if(settings.Desktop.Library==null) values["desktop"]!["library"]=null;
        return values.ToJsonString(new JsonSerializerOptions {WriteIndented=true})+Environment.NewLine;
    }

    private static void RemoveDefaults(JsonObject values,JsonObject defaults)
    {
        foreach(var key in values.Select(x=>x.Key).ToArray())
        {
            if(values[key] is JsonObject child && defaults[key] is JsonObject baseline)
            {
                RemoveDefaults(child,baseline);
                if(child.Count==0) values.Remove(key);
            }
            else if(JsonNode.DeepEquals(values[key],defaults[key])) values.Remove(key);
        }
    }

    // Retry the entire validation + replace step, never a delete/move fallback.
    internal void ReplaceWithRetry(Action replace)
    {
        for(int attempt=0;;attempt++)
        {
            try { replace(); return; }
            catch(IOException e) when(attempt<3 && transient?.Invoke(e)==true)
            { Thread.Sleep(20<<attempt); }
        }
    }

    internal void Save(Settings expected,Settings next,Action<Action>? commit=null)
    {
        validateHost?.Invoke(next);
        string document=Document(next);
        string file=FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string tmp=file+"."+Protocol.NewId()+".tmp";
        bool staged=false;
        try
        {
            using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                staged=true;
                output.Write(System.Text.Encoding.UTF8.GetBytes(document));
                output.Flush(true);
            }
            // Do not overwrite intervening hand edits or a malformed settings file.
            if(File.Exists(file))
            {
                ReplaceWithRetry(()=>
                {
                    Protocol.Require(!File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint),"INVALID_PATH");
                    Protocol.Require(JsonElement.DeepEquals(Wire.Value(expected),Wire.Value(Load())),"CONFIG_CHANGED");
                    if(commit==null) File.Replace(tmp,file,null); else commit(()=>File.Replace(tmp,file,null));
                });
            }
            else
            {
                Protocol.Require(JsonElement.DeepEquals(Wire.Value(expected),Wire.Value(new Settings())),"CONFIG_CHANGED");
                if(commit==null) File.Move(tmp,file); else commit(()=>File.Move(tmp,file));
            }
            staged=false;
        }
        finally { if(staged) File.Delete(tmp); }
    }
}
