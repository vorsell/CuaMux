using System.Threading.Channels;
using CuaMux.Manager;

namespace CuaMux.Client;

// Only the ordinary Manager host owns this queue. The panel can restart without replaying audio.
internal sealed class SoundQueue : IAsyncDisposable
{
    private readonly Channel<(SoundCue Cue,bool RespectQuiet,long Preview)> inbox =
        Channel.CreateBounded<(SoundCue,bool,long)>(new BoundedChannelOptions(8)
        {
            SingleReader=true, FullMode=BoundedChannelFullMode.DropOldest, AllowSynchronousContinuations=false
        });
    private readonly Task consumer;

    private long latestPreview;
    internal SoundQueue(Func<bool> canNotify,Action<SoundCue> play) : this(canNotify,(cue,_)=>play(cue)) { }
    internal SoundQueue(Func<bool> canNotify,Action<SoundCue,bool> play)=>consumer=ConsumeAsync(canNotify,play);
    public void Post(SoundCue cue,bool respectQuiet)=>inbox.Writer.TryWrite((cue,respectQuiet,0));

    // Only the panel can explicitly request a preview. Never let rapid previews evict real events.
    public void Preview(SoundCue cue)
    {
        if(inbox.Reader.Count<6) inbox.Writer.TryWrite((cue,false,Interlocked.Increment(ref latestPreview)));
    }

    private async Task ConsumeAsync(Func<bool> canNotify,Action<SoundCue,bool> play)
    {
        long protectedUntil=0;
        await foreach(var item in inbox.Reader.ReadAllAsync())
        {
            try
            {
                bool preview=item.Preview!=0;
                if(preview && (item.Preview!=Volatile.Read(ref latestPreview) ||
                    Environment.TickCount64<protectedUntil)) continue;
                if(item.RespectQuiet && !canNotify()) continue;
                play(item.Cue,preview);
                if(!preview && item.Cue is SoundCue.EmergencyStop or SoundCue.Resume)
                {
                    var wave=Clip(item.Cue);
                    protectedUntil=Environment.TickCount64+(wave.Length-44)*1000L/BitConverter.ToInt32(wave,28)+50;
                }
            }
            catch(Exception e) when(e is IOException or InvalidOperationException or DllNotFoundException
                or EntryPointNotFoundException or BadImageFormatException or PlatformNotSupportedException)
            {
                // Missing resources or unavailable audio must not fail the control path.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        inbox.Writer.TryComplete();
        await consumer;
    }


    // SND_ASYNC retains this address after the call returns. The four small pinned buffers
    // stay rooted for the lifetime of this Manager process. Never take paths from requests.
    private static readonly Lazy<byte[]>[] clips=Enum.GetValues<SoundCue>()
        .Select(cue=>new Lazy<byte[]>(()=>Read(cue))).ToArray();
    internal static byte[] Clip(SoundCue cue)=>clips[(int)cue].Value;

    private static byte[] Read(SoundCue cue)
    {
        using var stream=typeof(SoundQueue).Assembly.GetManifestResourceStream($"Audio.{cue}.wav")
            ??throw new InvalidOperationException("MISSING_AUDIO");
        var bytes=GC.AllocateArray<byte>(checked((int)stream.Length),pinned:true);
        stream.ReadExactly(bytes);
        return bytes;
    }
}
