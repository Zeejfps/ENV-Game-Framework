using ZGF.Audio.Decoding.Ogg;

namespace ZGF.Audio.Decoding.Vorbis;

/// <summary>A frame of the decoder's own output, counted from the first audio packet, before any trimming.</summary>
internal readonly record struct DecodedFrame(long Value)
{
    /// <summary>The frame <paramref name="frames"/> after this one.</summary>
    public DecodedFrame After(long frames) => new(Value + frames);

    /// <summary>How many frames this one is before <paramref name="later"/> (negative if after it).</summary>
    public long Before(DecodedFrame later) => later.Value - Value;
}

/// <summary>Where decoding may begin to reach a frame: decode the packet at <see cref="Predecessor"/> (its output
/// dropped, as a stream's first packet yields none) and the next one's output begins at <see cref="Begins"/>.</summary>
internal readonly record struct SeekAnchor(OggPackets.PacketStart Predecessor, DecodedFrame Begins);

/// <summary>A Vorbis stream's timeline, from its packets' block sizes (Vorbis I §4.3.8 and vorbis-clip.txt): how many
/// frames it plays, how many of the decoder's first frames are dropped, and where seeks start. Immutable.</summary>
internal sealed class VorbisTimeline
{
    private const int PacketsBetweenCancelChecks = 4096;
    private const int LeastAnchorSpacing = 4096;
    private const int MostAnchors = 65536;

    // The first _anchorCount are laid, in order of Begins.
    private readonly SeekAnchor[] _anchors;
    private readonly int _anchorCount;

    private VorbisTimeline(long frames, long discard, bool ended, OggPackets.PacketStart firstAudio, SeekAnchor[] anchors,
        int anchorCount, int largestPacket, long bytes)
    {
        Bytes = bytes;
        Frames = frames;
        Discard = discard;
        Gapless = ended;
        FirstAudio = firstAudio;
        _anchors = anchors;
        _anchorCount = anchorCount;
        LargestPacket = largestPacket;
    }

    /// <summary>How many frames the source plays.</summary>
    public long Frames { get; }

    /// <summary>How many of the decoder's first frames come before the source's frame 0.</summary>
    public long Discard { get; }

    /// <summary>Its first and last frames are those its encoder meant: it ended on an EOS page whose granule fixed
    /// its end.</summary>
    public bool Gapless { get; }

    public OggPackets.PacketStart FirstAudio { get; }

    /// <summary>The longest audio packet, in bytes: a decoder's packet buffer.</summary>
    public int LargestPacket { get; }

    /// <summary>How many seek anchors it laid: at most 65536.</summary>
    public int Anchors => _anchorCount;

    /// <summary>The memory it holds: its anchors and itself.</summary>
    public long Bytes { get; }

    /// <summary>The decoded frame that is played frame <paramref name="frame"/>, clamped to 0 to <see cref="Frames"/>:
    /// the only way from one to the other.</summary>
    public DecodedFrame DecodedOf(long frame) => new(Math.Clamp(frame, 0, Frames) + Discard);

    /// <summary>Where to begin decoding to reach played frame <paramref name="frame"/> (0 to
    /// <see cref="Frames"/>), and the decoded frame that is.</summary>
    public (SeekAnchor Anchor, DecodedFrame Target) AnchorFor(long frame)
    {
        var target = DecodedOf(frame);
        var lo = 0;
        var hi = _anchorCount - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (_anchors[mid].Begins.Value <= target.Value)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return (_anchors[lo], target);
    }

    /// <summary>Walks the stream's audio packets twice: once to fix its length and trim, once to lay seek anchors at a
    /// spacing that length allows.</summary>
    /// <exception cref="AudioFormatException">Its granules contradict its packets: its end before its start, or past
    /// what its last packet yields.</exception>
    /// <exception cref="AudioLimitException">It plays longer than allowed, or its anchors pass the budget.</exception>
    public static VorbisTimeline Read(byte[] file, OggStream stream, VorbisSetup setup, AudioOpenLimits limits,
        SourceBudget budget, CancellationToken ct)
    {
        var held = budget.Held;
        budget.TakeObject();
        var packets = new OggPackets(file, stream, ct);
        Span<byte> prefixBytes = stackalloc byte[VorbisPrefix.MostBytes];

        // First pass: each packet's output, and the granules of the first and last pages that give one.
        packets.MoveTo(setup.FirstAudio);
        var decoded = 0L;
        var previous = 0;
        var largest = 0;
        long? start = null;
        var startOnLastPage = false;
        long? endGranule = null;
        var beforeLast = 0L;

        // Counted across both passes, so cancellation is checked every so many packets walked, whichever pass.
        var walked = 0;
        while (packets.TryNext(prefixBytes, out var packet))
        {
            if (++walked % PacketsBetweenCancelChecks == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            largest = Math.Max(largest, packet.Length);
            var before = decoded;
            if (VorbisPrefix.TryRead(prefixBytes[..Math.Min(packet.Length, prefixBytes.Length)], setup, out var prefix))
            {
                var size = prefix.BlockSize(setup);
                decoded += previous == 0 ? 0 : previous / 4 + size / 4;
                previous = size;
            }

            if (packet.PageGranule == null)
            {
                continue;
            }

            var granule = packet.PageGranule.Value.Value;

            // The first granule after the headers fixes where the decoder's output sits on the stream's timeline
            // (libvorbisfile's _initial_pcmoffset).
            if (start == null)
            {
                start = granule - decoded;
                startOnLastPage = packet.EndsStream;
            }

            if (packet.EndsStream)
            {
                endGranule = granule;
                beforeLast = before;
            }
        }

        // When that first granule is also the last and falls short of what the packets yield, the stream is taken to
        // start at 0 and the granule cuts its end, not its beginning (libvorbis block.c, Vorbis I §A.2).
        var s = start ?? 0;
        if (startOnLastPage && s < 0)
        {
            s = 0;
        }

        var discard = Math.Max(-s, 0);
        var origin = Math.Max(s, 0);
        long frames;
        bool gapless;
        if (endGranule != null)
        {
            // The end may trim only within the last packet's output (in Int128: granules reach 2^63).
            var end = endGranule.Value;
            if (end < (Int128)beforeLast + s || end > (Int128)decoded + s)
            {
                throw new AudioFormatException("The Vorbis stream's last granule doesn't fall in its last packet.");
            }

            frames = end - origin;
            gapless = true;
        }
        else
        {
            frames = decoded - discard;
            gapless = false;
        }

        if (frames < 0 || discard > decoded)
        {
            throw new AudioFormatException("The Vorbis stream's granules put its end before its start.");
        }

        if ((Int128)frames * TimeSpan.TicksPerSecond > (Int128)limits.Longest.Ticks * setup.Rate.Hertz)
        {
            throw new AudioLimitException(AudioLimit.Duration, "The Vorbis stream plays longer than allowed.");
        }

        // Second pass: anchors, at least LeastAnchorSpacing decoded frames apart and at most MostAnchors in all.
        var spacing = Math.Max(LeastAnchorSpacing, decoded / (MostAnchors - 1) + 1);
        var anchorCount = (int)Math.Min(MostAnchors, decoded / spacing + 2);
        var anchors = budget.Array<SeekAnchor>(anchorCount);
        anchors[0] = new SeekAnchor(setup.FirstAudio, new DecodedFrame(0));
        var laid = 1;
        packets.MoveTo(setup.FirstAudio);
        var decodedAgain = 0L;
        previous = 0;
        OggPackets.PacketStart? predecessor = null;
        while (packets.TryNext(prefixBytes, out var packet))
        {
            if (++walked % PacketsBetweenCancelChecks == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            if (!VorbisPrefix.TryRead(prefixBytes[..Math.Min(packet.Length, prefixBytes.Length)], setup, out var prefix))
            {
                continue;
            }

            if (predecessor != null && laid < anchors.Length && decodedAgain - anchors[laid - 1].Begins.Value >= spacing)
            {
                anchors[laid++] = new SeekAnchor(predecessor.Value, new DecodedFrame(decodedAgain));
            }

            var size = prefix.BlockSize(setup);
            decodedAgain += previous == 0 ? 0 : previous / 4 + size / 4;
            previous = size;
            predecessor = packet.Start;
        }

        if (decodedAgain != decoded)
        {
            throw new InvalidOperationException("The Vorbis timeline's two passes disagree.");
        }

        // The reader is done with; the timeline itself is held.
        budget.Give(1, SourceBudget.ObjectBytes);
        budget.TakeObject();
        return new VorbisTimeline(frames, discard, gapless, setup.FirstAudio, anchors, laid, largest, budget.Held - held);
    }
}
