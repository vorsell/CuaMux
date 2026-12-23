using System.Text;
using System.Text.RegularExpressions;
using CuaMux.Contracts;

namespace CuaMux.Manager;

internal sealed class Results
{
    private sealed class Entry((string, string) key, string text, int pageSize, long now, Actor? gui)
    {
        // The panel projection is the only cached result containing a mixture of ownership,
        // delegated review and scoped management rights. Revalidate before AND after search.
        private readonly int? version=gui?.Access.Version;
        private readonly string? review=gui?.ReviewDelegation?.Id;
        public bool Valid(Caller caller,long at)=>version==null ||
            (caller.Actor.Access.Version==version &&
             caller.Actor.Has(Rights.Gui,at,caller.Actor.Access.Session) &&
             caller.Actor.ReviewDelegation?.Id==review &&
             (caller.Actor.ReviewDelegation==null || caller.Actor.ReviewDelegation.Until>at));
        public string Id { get; } = Protocol.NewId();
        public (string, string) Key => key;
        public string Text => text;
        public int Size => pageSize;
        public long Used { get; set; } = now;
        public int[] Starts { get; } = Offsets(text);
        public int Total => Starts.Length - 1;
        public int Pages => Math.Max(1, (Total + Size - 1) / Size);
        public long Bytes => text.Length * 2L + Starts.Length * 4L;

        private static int[] Offsets(string value)
        {
            int[] offsets = new int[value.EnumerateRunes().Count() + 1];
            int i = 0;
            foreach (var rune in value.EnumerateRunes())
            {
                offsets[i + 1] = offsets[i] + rune.Utf16SequenceLength;
                i++;
            }
            return offsets;
        }

        private int Character(int index)
        {
            int n = Array.BinarySearch(Starts, index);
            return n < 0 ? ~n - 1 : n;
        }

        public ClientReply Read(ClientCommand q, bool cached = true)
        {
            int page = q.Page ?? 1;
            Protocol.Require(page <= Pages, "INVALID_PAGE");
            int start = (page - 1) * Size;
            int length = Math.Min(Size, Total - start);
            Protocol.Require(q.Offset <= length, "INVALID_OFFSET");
            int from = start + q.Offset;
            int count = Math.Min(q.Count ?? Size, length - q.Offset);
            if (q.Search == null)
            {
                int end = q.Offset + count;
                return ClientReply.Done(new
                {
                    resultId = cached ? Id : null, cached, page, totalPages = Pages, totalChars = Total,
                    pageLength = length, q.Offset, count, text = Text[Starts[from]..Starts[from + count]],
                    nextOffset = end < length ? (int?)end : null, nextPage = page < Pages ? (int?)page + 1 : null
                });
            }
            if (q.Page == null) count = Total;
            var matches = new List<object>();
            int hit = 0;
            try
            {
                var flags = RegexOptions.CultureInvariant | (q.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
                var matcher = new Regex(q.Regex ? q.Search : Regex.Escape(q.Search), flags, TimeSpan.FromMilliseconds(500));
                var input = Text[Starts[from]..Starts[from + count]];
                var began = Environment.TickCount64;
                foreach (var match in matcher.EnumerateMatches(input))
                {
                    Protocol.Require(Environment.TickCount64 - began <= 500, "SEARCH_TIMEOUT");
                    if (hit++ < q.Skip) continue;
                    if (matches.Count == 50) break;
                    int absolute = Starts[from] + match.Index;
                    int at = Character(absolute);
                    int n = Character(absolute + match.Length) - at;
                    matches.Add(new { page = at / Size + 1, offset = at % Size, length = n,
                        preview = Text[Starts[at]..Starts[at + Math.Min(160, n)]] });
                }
            }
            catch (RegexMatchTimeoutException) { throw new ProtocolException("SEARCH_TIMEOUT"); }
            catch (ArgumentException) { throw new ProtocolException("INVALID_REGEX"); }
            return ClientReply.Done(new { resultId = Id, matches, nextSkip = hit > q.Skip + 50L ? (int?)q.Skip + 50 : null });
        }
    }

    private readonly List<Entry> items = [];
    public void Clear()=>items.Clear();
    public object List(Caller c,long now)=>items.Where(e=>e.Key==c.Key && e.Valid(c,now))
        .OrderByDescending(e=>e.Used).Select(e=>new {resultId=e.Id,e.Used,characters=e.Total,pageSize=e.Size,
            pages=Math.Max(1,(e.Total+e.Size-1)/e.Size)}).ToArray();
    public object Remove(Caller c,string? id,long now)
    {
        int removed=items.RemoveAll(e=>e.Key==c.Key && (id==null || e.Id==id && e.Valid(c,now)));
        Protocol.Require(id==null || removed>0,"RESULT_NOT_FOUND");
        return new {removed};
    }
    public void Forget(Caller caller)=>items.RemoveAll(e=>e.Key==caller.Key);
    public bool Contains(Caller caller,string id,long now)=>items.Any(e=>e.Key==caller.Key && e.Id==id && e.Valid(caller,now));
    public void Expire(long now, ResultSettings settings) =>
        items.RemoveAll(e => e.Used + settings.CacheSeconds * 1000L <= now);

    public ClientReply Store(Caller actor, string text, long now, ResultSettings settings, bool panel=false)
    {
        Expire(now, settings);
        var e = new Entry(actor.Key, text, settings.PageChars, now, panel?actor.Actor:null);
        long budget = settings.CacheMiB * 1048576L;
        bool cached = e.Bytes <= budget;
        if (cached)
        {
            while (items.Count(x => x.Key == actor.Key) >= settings.MaxResults)
                items.RemoveAt(items.FindIndex(x => x.Key == actor.Key));
            while (items.Count >= 1024 || items.Sum(x => x.Bytes) + e.Bytes > budget) items.RemoveAt(0);
            items.Add(e);
        }
        return e.Read(new(CommandKind.Result), cached);
    }

    // Return a stable reader so potentially expensive searches run outside the manager lock.
    public Func<ClientReply> Reader(Caller actor, ClientCommand q, long now, ResultSettings settings)
    {
        Expire(now, settings);
        var e = items.FirstOrDefault(x => x.Key == actor.Key && x.Id == q.Id && x.Valid(actor,now))
            ?? throw new ProtocolException("RESULT_NOT_FOUND");
        e.Used = now;
        items.Remove(e);
        items.Add(e);
        return () => e.Read(q);
    }
}
