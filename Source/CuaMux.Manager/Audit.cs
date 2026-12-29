using System.Text.Json;
using System.Text.Json.Serialization;
using CuaMux.Contracts;

namespace CuaMux.Manager;

// Only server-generated identifiers and allowlisted operation names enter the journal.
public sealed record AuditEvent(long At, string Action, string Outcome, string? Actor = null,
    string? Session = null, string? Reference = null, int? Step = null, string? Source = null,
    string? Generation = null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Delivery = null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Space = null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Effect = null)
{
    // This describes the request handed to the executor, not the actual desktop focus.
    internal static AuditEvent Dispatching(long at,ClientStep step,string actor,string session,string job,int index,string generation)
    {
        bool input=step.Action is ActionKind.Click or ActionKind.DoubleClick or ActionKind.Drag or ActionKind.Scroll
            or ActionKind.ScrollControl or ActionKind.Press or ActionKind.Type or ActionKind.SetValue or ActionKind.MovePointer;
        string? space=step.Coordinate ? step.Space switch
        {
            null or "screenshot" => "screenshot",
            "client" or "window" or "screen" or "normalized" => step.Space,
            _ => null
        } : null;
        return new(at,step.Action.ToString(),"Dispatching",actor,session,job,index,Generation:generation,
            Delivery:input ? step.Foreground ? "foreground" : "background" : null,Space:space);
    }
}
public interface IAudit
{
    bool Healthy { get; }
    void Write(AuditEvent entry);
}

public sealed class FileAudit : IAudit
{
    private readonly DirectoryInfo folder;
    private readonly long maxFile, maxTotal, age;
    private readonly Func<string, FileMode, Stream> open;
    private string? current;
    private long sweepAt;
    public bool Healthy { get; private set; } = true;

    public FileAudit(string path, AuditSettings settings) : this(path, settings.MaxFileMiB * 1048576L,
        settings.MaxTotalMiB * 1048576L, settings.RetentionDays) { }

    internal FileAudit(string path, long file, long total, int days, Func<string, FileMode, Stream>? writer = null)
    {
        folder = new(path);
        open = writer ?? ((name, mode) => new FileStream(name, mode, FileAccess.Write, FileShare.Read));
        (maxFile, maxTotal, age) = (file, total, days * 86400000L);
    }

    public void Write(AuditEvent entry)
    {
        try
        {
            if (!Healthy) Append(entry with { Action = "Audit", Outcome = "Gap" });
            Append(entry);
            Healthy = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Healthy = false;
            current = null;
        }
    }

    private void Append(AuditEvent record)
    {
        folder.Create();
        folder.Refresh();
        if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(record);
        if (current == null || new FileInfo(current).Length + bytes.Length + 1 > maxFile ||
            record.At >= sweepAt)
        {
            current = null;
            var files = folder.EnumerateFiles("Audit-*.jsonl", SearchOption.TopDirectoryOnly)
                .Where(f => f.Name.Length == 44 && Guid.TryParseExact(f.Name[6..^6], "N", out _) &&
                    !f.Attributes.HasFlag(FileAttributes.ReparsePoint)).OrderBy(f => f.LastWriteTimeUtc).ToArray();
            long sum = files.Sum(f => f.Length);
            foreach (var file in files)
            {
                if (sum + maxFile <= maxTotal && new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds() > record.At - age)
                    break;
                sum -= file.Length;
                file.Delete();
            }
            sweepAt = record.At + 86400000;
        }
        var path = current ?? Path.Combine(folder.FullName, $"Audit-{Protocol.NewId()}.jsonl");
        using var output = open(path, current == null ? FileMode.CreateNew : FileMode.Append);
        output.Write(bytes);
        output.WriteByte(10);
        current = path;
    }
}
