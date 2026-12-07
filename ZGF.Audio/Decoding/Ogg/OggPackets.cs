namespace ZGF.Audio.Decoding.Ogg;

/// <summary>A whole packet of the stream.</summary>
/// <param name="Start">Where it begins, to come back to with <see cref="OggPackets.MoveTo"/>.</param>
/// <param name="Length">Its length in bytes, however many were copied.</param>
/// <param name="PageGranule">The granule of the page it ends on, when it is the last packet to end there; else null.</param>
/// <param name="StartsPage">It begins its page (the page's first segment, not continuing an earlier packet).</param>
/// <param name="EndsStream">It is the last packet of an EOS page.</param>
internal readonly record struct OggPacket(OggPackets.PacketStart Start, int Length, Granule? PageGranule, bool StartsPage, bool EndsStream);

/// <summary>Reads the packets of a checked <see cref="OggStream"/> in order, from its first or from any packet's
/// start, copying each into a caller's buffer. One reader per user; not thread-safe. Allocates nothing.</summary>
internal sealed class OggPackets
{
    private readonly byte[] _file;
    private readonly OggStream _stream;

    private OggPage _page;
    private bool _done;
    private int _segment;
    private int _bodyAt;

    public OggPackets(byte[] file, OggStream stream)
    {
        _file = file;
        _stream = stream;
        if (!OggPage.TryRead(file, stream.First, out _page))
        {
            throw new InvalidOperationException("A checked Ogg stream has a damaged first page.");
        }

        _bodyAt = _page.BodyStart;
    }

    /// <summary>Where a packet begins: the stream it is of, the page it begins on and its first segment there. Only a
    /// reader makes one, from where it stands as it starts a packet, so each is a real packet start of a checked
    /// stream; <see cref="MoveTo"/> takes back only those of its own stream (a default one is of none).</summary>
    public readonly struct PacketStart
    {
        private PacketStart(OggStream stream, OggOffset page, int segment)
        {
            Stream = stream;
            Page = page;
            Segment = segment;
        }

        public OggStream? Stream { get; }

        public OggOffset Page { get; }

        public int Segment { get; }

        /// <summary>Where the reader's next packet begins; false (and default) at the stream's end.</summary>
        internal static bool TryNext(OggPackets reader, out PacketStart start)
        {
            if (!reader.SkipToSegment())
            {
                start = default;
                return false;
            }

            start = new PacketStart(reader._stream, reader._page.Start, reader._segment);
            return true;
        }
    }

    /// <summary>Moves to a packet's start, as an earlier <see cref="OggPacket.Start"/> of a reader of this stream gave
    /// it.</summary>
    /// <exception cref="ArgumentOutOfRangeException">It is another stream's start, or a default one.</exception>
    public void MoveTo(PacketStart start)
    {
        if (!ReferenceEquals(start.Stream, _stream))
        {
            throw new ArgumentOutOfRangeException(nameof(start), start, "Not a packet start of this stream.");
        }

        if (!OggPage.TryRead(_file, start.Page, out _page))
        {
            throw new InvalidOperationException("A checked Ogg stream has a damaged page.");
        }

        _done = false;
        _segment = start.Segment;
        _bodyAt = _page.BodyStart;
        var lacing = _page.Lacing(_file);
        for (var i = 0; i < start.Segment; i++)
        {
            _bodyAt += lacing[i];
        }
    }

    /// <summary>Reads the next whole packet, copying as much of it as fits into <paramref name="into"/>; false at the
    /// stream's end (including where its last packet is left open by a file cut short).</summary>
    public bool TryNext(Span<byte> into, out OggPacket packet)
    {
        packet = default;
        if (!PacketStart.TryNext(this, out var start))
        {
            return false;
        }

        var startsPage = _segment == 0 && !_page.Continued;
        var length = 0;
        while (true)
        {
            if (!SkipToSegment())
            {
                return false;
            }

            var lacing = _page.Lacing(_file);
            var lace = lacing[_segment];
            var copy = Math.Clamp(into.Length - length, 0, lace);
            if (copy > 0)
            {
                _file.AsSpan(_bodyAt, copy).CopyTo(into[length..]);
            }

            length += lace;
            _bodyAt += lace;
            _segment++;
            if (lace == 255)
            {
                continue;
            }

            var lastToEnd = true;
            for (var i = _segment; i < _page.Segments; i++)
            {
                if (lacing[i] < 255)
                {
                    lastToEnd = false;
                    break;
                }
            }

            packet = new OggPacket(start, length, lastToEnd ? _page.Granule : null, startsPage, lastToEnd && _page.Eos);
            return true;
        }
    }

    /// <summary>Makes the reader stand on a segment, moving to the stream's next page when its page is used up;
    /// false past the stream's last page.</summary>
    private bool SkipToSegment()
    {
        while (!_done && _segment >= _page.Segments)
        {
            if (!NextOwnPage(_page.End, out var next))
            {
                _done = true;
                break;
            }

            _page = next;
            _segment = 0;
            _bodyAt = _page.BodyStart;
        }

        return !_done;
    }

    // Up to the stream's end the file is whole pages (FindVorbis made sure), so each next page is read where the last
    // ended, other streams' passed over.
    private bool NextOwnPage(OggOffset from, out OggPage page)
    {
        var at = from;
        while (at.Value < _stream.End.Value)
        {
            if (!OggPage.TryRead(_file, at, out page))
            {
                throw new InvalidOperationException("A checked Ogg stream has a damaged page.");
            }

            if (page.Serial == _stream.Serial)
            {
                return true;
            }

            at = page.End;
        }

        page = default;
        return false;
    }
}
