namespace ZGF.Audio.Decoding.Ogg;

/// <summary>The one Vorbis logical stream of an Ogg file, its pages checked: it starts at a BOS page in the file's
/// opening group of BOS pages, its sequence numbers run on from 0 with none missing, each page's continued flag agrees
/// with the page before, a page where no packet ends says so (granule -1), granules never go back, and between its first
/// and last page the file is whole pages (its own or other streams'). Built only by <see cref="FindVorbis"/>.</summary>
internal sealed class OggStream
{
    private const int PagesBetweenCancelChecks = 256;

    private OggStream(uint serial, OggOffset first, OggOffset end, bool ended)
    {
        Serial = serial;
        First = first;
        End = end;
        Ended = ended;
    }

    public uint Serial { get; }

    /// <summary>Its BOS page.</summary>
    public OggOffset First { get; }

    /// <summary>Just past its last page that passed every check: nothing of it lies beyond.</summary>
    public OggOffset End { get; }

    /// <summary>Its last page is an EOS page. When not, the file was cut short or broke at its end (a damaged page, or
    /// one failing a check, with no page of the stream after it), and a packet left open at <see cref="End"/> is
    /// lost.</summary>
    public bool Ended { get; }

    /// <summary>Finds and checks the Vorbis stream of an Ogg file. The stream may break only at its end: anything
    /// wrong inside it (a damaged page, whatever stream it was, or a page of the stream failing a check) with a page of
    /// the stream after it is malformed; with none after it, the stream is cut short there. A page numbered out of turn
    /// is malformed wherever it is (a page is missing or out of order), as is a first page that fails a check.</summary>
    /// <exception cref="AudioFormatException">The file's first page is damaged, or the stream breaks before its end,
    /// or a stream begins inside it.</exception>
    /// <exception cref="AudioUnsupportedException">There is no Vorbis stream (the first stream's codec is named),
    /// more than one, or the file is chained (a stream begins after the Vorbis stream ends).</exception>
    public static OggStream FindVorbis(ReadOnlySpan<byte> file, CancellationToken ct)
    {
        if (!OggPage.TryRead(file, new OggOffset(0), out var page) || !page.Bos)
        {
            throw new AudioFormatException("The file's first Ogg page is damaged.");
        }

        // The opening group: every stream's BOS page comes before any other page (RFC 3533).
        var serials = new HashSet<uint>();
        var vorbis = new List<OggPage>();
        string? firstCodec = null;
        var at = new OggOffset(0);
        while (OggPage.TryRead(file, at, out page) && page.Bos)
        {
            if (serials.Count % PagesBetweenCancelChecks == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            if (!serials.Add(page.Serial))
            {
                throw new AudioFormatException("Two streams in the file share a serial number.");
            }

            var codec = CodecOf(file, page);
            firstCodec ??= codec;
            if (codec == VorbisCodec)
            {
                vorbis.Add(page);
            }

            at = page.End;
        }

        if (vorbis.Count == 0)
        {
            throw new AudioUnsupportedException(firstCodec!);
        }

        if (vorbis.Count > 1)
        {
            throw new AudioUnsupportedException("Ogg with several Vorbis streams");
        }

        var serial = vorbis[0].Serial;
        var groupEnd = at.Value;
        var expected = 0u;
        var openPacket = false;
        Granule? lastGranule = null;
        var end = default(OggOffset);
        var ended = false;

        // Why the stream broke, once it has: from then on, a page of it means it went on past the break.
        string? broken = null;
        at = new OggOffset(0);
        var pages = 0;
        while (true)
        {
            var found = OggPage.TryNext(file, at, file.Length, ct, out page, out var skippedDamage);
            if (skippedDamage && expected > 0 && !ended)
            {
                broken ??= "A page inside the Vorbis stream is damaged.";
            }

            if (!found)
            {
                break;
            }

            if (++pages % PagesBetweenCancelChecks == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            at = page.End;
            if (page.Bos && page.Start.Value >= groupEnd)
            {
                // A stream beginning after the Vorbis stream ended (whatever its serial) is the file's next link.
                if (ended)
                {
                    throw new AudioUnsupportedException("Chained Ogg");
                }

                throw new AudioFormatException("A new stream begins inside the Vorbis stream.");
            }

            if (page.Serial != serial)
            {
                if (!serials.Contains(page.Serial) && !ended && broken == null)
                {
                    throw new AudioFormatException("A page belongs to no stream the file began.");
                }

                continue;
            }

            if (broken != null)
            {
                throw new AudioFormatException(broken);
            }

            if (ended)
            {
                throw new AudioFormatException("A page follows the end of the Vorbis stream.");
            }

            // A page numbered other than next says pages are missing or out of order, even as the last there is.
            if (page.Sequence != expected)
            {
                throw new AudioFormatException("A page of the Vorbis stream is missing, repeated or out of order.");
            }

            var nextOpen = page.Segments > 0 ? page.EndsInsidePacket(file) : openPacket;
            broken = Check(file, page, expected, openPacket, nextOpen, lastGranule);
            if (broken != null)
            {
                if (expected == 0)
                {
                    throw new AudioFormatException(broken);
                }

                continue;
            }

            expected++;
            openPacket = nextOpen;

            if (page.CompletedPackets(file) > 0 && page.Granule != null)
            {
                lastGranule = page.Granule;
            }

            end = page.End;
            ended = page.Eos;
        }

        return new OggStream(serial, vorbis[0].Start, end, ended);
    }

    // Why a page of the stream doesn't follow on from the ones before; null when it does.
    private static string? Check(ReadOnlySpan<byte> file, OggPage page, uint expected, bool openPacket, bool nextOpen,
        Granule? lastGranule)
    {
        if (page.Bos != (expected == 0))
        {
            return "The Vorbis stream's BOS flag is out of place.";
        }

        if (page.Continued != openPacket)
        {
            return openPacket
                ? "A page doesn't continue the packet the page before left open."
                : "A page continues a packet no page left open.";
        }

        if (page.CompletedPackets(file) == 0 && page.Granule != null)
        {
            return "A page where no packet ends gives a granule.";
        }

        if (page.Granule != null && lastGranule != null && page.Granule.Value.Value < lastGranule.Value.Value)
        {
            return "A page's granule goes back.";
        }

        if (page.Eos && nextOpen)
        {
            return "The Vorbis stream ends inside a packet.";
        }

        return null;
    }

    private const string VorbisCodec = "Ogg Vorbis";

    /// <summary>What a BOS page's first packet (as much of it as the page holds) says its stream is.</summary>
    private static string CodecOf(ReadOnlySpan<byte> file, OggPage bos)
    {
        var length = 0;
        foreach (var lace in bos.Lacing(file))
        {
            length += lace;
            if (lace < 255)
            {
                break;
            }
        }

        var body = file.Slice(bos.BodyStart, length);
        if (body.StartsWith("\x01vorbis"u8))
        {
            return VorbisCodec;
        }

        if (body.StartsWith("OpusHead"u8))
        {
            return "Opus";
        }

        if (body.StartsWith("\u007FFLAC"u8))
        {
            return "Ogg FLAC";
        }

        if (body.StartsWith("Speex   "u8))
        {
            return "Speex";
        }

        if (body.Length > 0 && body[0] == 0x80 && body[1..].StartsWith("theora"u8))
        {
            return "Ogg Theora";
        }

        return "Ogg";
    }
}
