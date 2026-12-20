using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CuaMux.Contracts;
using static CuaMux.Contracts.SettingEffect;
using static CuaMux.Contracts.SettingKind;

namespace CuaMux.Manager;

// The same allowlist drives display, patch validation and reload. Never bind arbitrary
// JSON paths from panel input, and never promote a restart-only value into a live service.
internal static class SettingsPolicy
{
    private sealed record Field(string Key,string Group,SettingKind Kind,SettingEffect Effect,
        string[]? Choices=null,int? Min=null,int? Max=null);
    private static readonly Field[] fields=
    [
        new("gui.language","general",Choice,Live,["zh","en"]),
        new("gui.theme","general",Choice,Live,["system","light","dark"]),
        new("gui.startup","general",Choice,Restart,["off","tray","window"]),
        new("gui.allowShow","general",Toggle,Live),
        new("gui.restartLimit","general",Number,Next,null,0,5),

        new("idleAction","services",Choice,Live,["auto","standby","keepAlive","exit"]),
        new("idleSeconds","services",Number,Live,null,1,2592000),
        new("executorIdleSeconds","services",Number,Live,null,0,2592000),
        new("elevation.executorIdleSeconds","services",Number,Live,null,1,86400),
        new("elevation.brokerSeconds","services",Number,Live,null,0,2592000),

        new("leaseSeconds","sessions",Number,Next,null,1,86400),
        new("chainSeconds","sessions",Number,Next,null,0,60),
        new("queue.maxTotal","sessions",Number,Live,null,1,1024),
        new("queue.maxPerSession","sessions",Number,Live,null,1,1024),
        new("queue.ttlSeconds","sessions",Number,Next,null,1,3600),
        new("queue.resultSeconds","sessions",Number,Live,null,1,3600),
        new("queue.resultMiB","sessions",Number,Live,null,1,256),

        new("autoAssign","management",Toggle,Next),
        new("management.leaseSeconds","management",Number,Next,null,0,2592000),
        new("management.renewOnActivity","management",Toggle,Live),
        new("management.takeoverIdleSeconds","management",Number,Live,null,0,2592000),
        new("management.exclusiveSessions","management",Toggle,Live),
        new("management.initialReviewer","management",Toggle,Next),
        new("management.allowStop","management",Toggle,Next),
        new("management.allowResume","management",Toggle,Next),
        new("management.sessionStop","management",Toggle,Live),
        new("management.sessionResume","management",Toggle,Live),
        new("requests.management","management",Choice,Next,["twoStep","reviewer","dialog","direct"]),
        new("requests.elevation","management",Choice,Next,["twoStep","reviewer","dialog","direct"]),
        new("requests.timeoutSeconds","management",Number,Next,null,5,600),
        new("requests.reviewerWaitSeconds","management",Number,Live,null,0,600),

        new("elevation.enabled","elevation",Toggle,Live),
        new("elevation.allowPrestart","elevation",Toggle,Live),
        new("elevation.notification","elevation",Choice,Live,["off","first","grant","always"]),
        new("elevation.minimumNotification","elevation",Choice,Live,["off","first","grant","always"]),
        new("elevation.notifyStartup","elevation",Toggle,Next),
        new("elevation.grant.defaultDurationSeconds","elevation",Number,Next,null,1,86400),
        new("elevation.grant.defaultMaxOperations","elevation",Number,Next,null,1,100000),
        new("elevation.grant.maxSeconds","elevation",Number,Live,null,1,86400),
        new("elevation.grant.maxOperations","elevation",Number,Live,null,1,100000),
        new("elevation.grant.defaultAbilities","elevation",Multiple,Next,["read","activate","window","input"]),
        new("elevation.grant.allowedAbilities","elevation",Multiple,Live,["read","activate","window","input"]),

        new("emergencyStop.enabled","stop",Toggle,Live),
        new("emergencyStop.hotkey","stop",Text,Live),
        new("emergencyStop.consume","stop",Toggle,Live),
        new("emergencyStop.followElevation","stop",Toggle,Live),
        new("emergencyStop.requireManualResume","stop",Toggle,Live),
        new("stopPolicy","stop",Choice,Live,["retain","revoke","shutdownBroker"]),

        new("desktop.probeMode","tree",Choice,Next,["async","sync","off"]),
        new("desktop.probeWaitMs","tree",Number,Next,null,0,1000),
        new("desktop.probeTimeoutMs","tree",Number,Next,null,100,60000),
        new("desktop.snapshots","tree",Number,Next,null,1,16),
        new("desktop.cacheMiB","tree",Number,Next,null,1,512),

        new("results.pageChars","results",Number,Next,null,1,16000),
        new("results.maxResults","results",Number,Live,null,1,64),
        new("results.cacheSeconds","results",Number,Live,null,1,86400),
        new("results.cacheMiB","results",Number,Live,null,1,512),

        new("sounds.enabled","feedback",Toggle,Live),
        new("sounds.emergencyStop","feedback",Toggle,Live),
        new("sounds.resume","feedback",Toggle,Live),
        new("sounds.warning","feedback",Toggle,Live),
        new("sounds.respectQuiet","feedback",Toggle,Live),
        new("approvalNotification.windows","feedback",Toggle,Live),
        new("approvalNotification.sound","feedback",Toggle,Live),
        new("approvalNotification.reviewerDelaySeconds","feedback",Number,Live,null,0,600),
        new("approvalNotification.intervalSeconds","feedback",Number,Live,null,1,3600),
        new("approvalNotification.repeatSeconds","feedback",Number,Live,null,0,3600),
        new("approvalNotification.notifyWhenFocused","feedback",Toggle,Live),
        new("approvalNotification.autoShow","feedback",Toggle,Live),
        new("approvalNotification.autoFocus","feedback",Toggle,Live),

        new("logsDirectory","storage",SettingKind.Directory,Restart),
        new("screenshotsDirectory","storage",SettingKind.Directory,Next),
        new("audit.retentionDays","storage",Number,Restart,null,1,3650),
        new("audit.maxFileMiB","storage",Number,Restart,null,1,1024),
        new("audit.maxTotalMiB","storage",Number,Restart,null,1,8192),

        new("desktop.library","advanced",Library,Restart),
        new("startupSeconds","advanced",Number,Restart,null,1,120),
    ];
    private static readonly Dictionary<string,Field> byKey=fields.ToDictionary(x=>x.Key);
    internal static JsonObject Object(Settings settings)=>JsonNode.Parse(Wire.Encode(settings))!.AsObject();
    private static readonly JsonObject defaults=Object(new());

    private static (JsonObject Parent,string Name) Locate(JsonObject data,string key)
    {
        var parts=key.Split('.');
        for(int i=0;i<parts.Length-1;i++) data=data[parts[i]]!.AsObject();
        return (data,parts[^1]);
    }
    private static string Read(JsonObject data,Field field)
    {
        var (parent,name)=Locate(data,field.Key);
        return parent[name] switch
        {
            null=>"",
            JsonArray a=>string.Join(",",a.Select(x=>x!.GetValue<string>())),
            JsonValue v when v.GetValueKind()==JsonValueKind.String=>v.GetValue<string>(),
            var other=>other.ToJsonString()
        };
    }

    internal static SettingInfo[] Describe(Settings saved,Settings current)
    {
        var disk=Object(saved);var live=Object(current);
        return fields.Select(f=>new SettingInfo(f.Key,f.Group,f.Kind,f.Effect,
            Read(defaults,f),Read(disk,f),Read(live,f),f.Choices,f.Min,f.Max)).ToArray();
    }

    private static JsonNode? Value(Field f,string text)
    {
        switch(f.Kind)
        {
            case Toggle:
                Protocol.Require(text is "true" or "false","INVALID_SETTING");
                return JsonValue.Create(text=="true");
            case Number:
                Protocol.Require(int.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out var n) &&
                    n>=f.Min && n<=f.Max,"INVALID_SETTING");
                return JsonValue.Create(n);
            case Choice:
                Protocol.Require(f.Choices!.Contains(text),"INVALID_SETTING");
                return JsonValue.Create(text);
            case Multiple:
                var names=text.Split(',');
                Protocol.Require(names.All(f.Choices!.Contains) && names.Distinct().Count()==names.Length,"INVALID_SETTING");
                return JsonSerializer.SerializeToNode(names);
            case Library when text=="":return null;
            default:return JsonValue.Create(text);
        }
    }

    internal static Settings Patch(Settings basis,IEnumerable<SettingEdit> edits,bool live)
    {
        var data=Object(basis);
        int count=0;
        foreach(var edit in edits)
        {
            if(!byKey.TryGetValue(edit.Key,out var field)) throw new ProtocolException("UNKNOWN_SETTING");
            if(live && field.Effect==Restart) continue;
            var (parent,key)=Locate(data,field.Key);
            parent[key]=Value(field,edit.Value);
            count++;
        }
        Protocol.Require(count>0,"RESTART_REQUIRED");
        var next=Wire.Decode<Settings>(JsonSerializer.SerializeToUtf8Bytes(data));
        next.Validate();
        return next;
    }

    internal static Settings Reload(Settings current,Settings saved,out bool restart)
    {
        var fields=Describe(saved,current);
        restart=fields.Any(f=>f.Effect==Restart && f.Saved!=f.Current);
        return Patch(current,fields.Select(f=>new SettingEdit(f.Key,f.Saved)),true);
    }
}
