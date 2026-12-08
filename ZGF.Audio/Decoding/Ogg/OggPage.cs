using System.Buffers.Binary;

namespace ZGF.Audio.Decoding.Ogg;

/// <summary>A byte offset into an Ogg file.</summary>
internal readonly record struct OggOffset(int Value);

/// <summary>A page's granule position where a packet ends on it: never negative. The raw <c>-1</c> ("no packet ends
/// here") is <c>null</c> where a <see cref="Granule"/> is optional; other negative values are a damaged page.</summary>
internal readonly record struct Granule
{
    private Granule(long value)
    {
        Value = value;
    }

    public long Value { get; }

    /// <summary>Parses a raw granule: <c>-1</c> is <paramref name="granule"/> null; another negative value fails.</summary>
    public static bool TryParse(long raw, out Granule? granule)
    {
        if (raw == -1)
        {
            granule = null;
            return true;
        }

        if (raw < 0)
        {
            granule = null;
            return false;
        }

        granule = new Granule(raw);
        return true;
    }

    public override string ToString() => Value.ToString();
}

/// <summary>One Ogg page whose header, lacing and body lie within the file, whose version is 0, whose flags are only
/// continued/BOS/EOS, whose granule is -1 or non-negative, and whose CRC matches. Nothing else is ever built.</summary>
internal readonly record struct OggPage
{
    private const int HeaderSize = 27;
    private const byte FlagContinued = 1;
    private const byte FlagBos = 2;
    private const byte FlagEos = 4;

    private OggPage(OggOffset start, byte flags, Granule? granule, uint serial, uint sequence, int segments, int bodyLength)
    {
        Start = start;
        Flags = flags;
        Granule = granule;
        Serial = serial;
        Sequence = sequence;
        Segments = segments;
        BodyLength = bodyLength;
    }

    public OggOffset Start { get; }

    private byte Flags { get; }

    /// <summary>Where the last packet completing on this page ends; null where none completes.</summary>
    public Granule? Granule { get; }

    public uint Serial { get; }

    public uint Sequence { get; }

    /// <summary>How many lacing values the page has, 0 to 255.</summary>
    public int Segments { get; }

    public int BodyLength { get; }

    /// <summary>Its first segment continues a packet begun on an earlier page.</summary>
    public bool Continued => (Flags & FlagContinued) != 0;

    public bool Bos => (Flags & FlagBos) != 0;

    public bool Eos => (Flags & FlagEos) != 0;

    public int BodyStart => Start.Value + HeaderSize + Segments;

    public OggOffset End => new(BodyStart + BodyLength);

    public ReadOnlySpan<byte> Lacing(ReadOnlySpan<byte> file) => file.Slice(Start.Value + HeaderSize, Segments);

    /// <summary>How many packets complete on this page (lacing values under 255).</summary>
    public int CompletedPackets(ReadOnlySpan<byte> file)
    {
        var count = 0;
        foreach (var lace in Lacing(file))
        {
            if (lace < 255)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>Its last segment is 255 long, so its last packet goes on to the next page.</summary>
    public bool EndsInsidePacket(ReadOnlySpan<byte> file) => Segments > 0 && Lacing(file)[^1] == 255;

    /// <summary>Reads the page at <paramref name="at"/>; false when there is none there, or it is damaged or cut short.</summary>
    public static bool TryRead(ReadOnlySpan<byte> file, OggOffset at, out OggPage page)
    {
        page = default;
        var start = at.Value;
        if (start < 0 || file.Length - start < HeaderSize)
        {
            return false;
        }

        var header = file.Slice(start, HeaderSize);
        if (!header.StartsWith("OggS"u8) || header[4] != 0)
        {
            return false;
        }

        var flags = header[5];
        if ((flags & ~(FlagContinued | FlagBos | FlagEos)) != 0)
        {
            return false;
        }

        if (!Ogg.Granule.TryParse(BinaryPrimitives.ReadInt64LittleEndian(header[6..]), out var granule))
        {
            return false;
        }

        var segments = header[26];
        if (file.Length - start - HeaderSize < segments)
        {
            return false;
        }

        var bodyLength = 0;
        foreach (var lace in file.Slice(start + HeaderSize, segments))
        {
            bodyLength += lace;
        }

        var length = HeaderSize + segments + bodyLength;
        if (file.Length - start < length)
        {
            return false;
        }

        var stored = BinaryPrimitives.ReadUInt32LittleEndian(header[22..]);
        if (OggCrc.Of(file.Slice(start, length)) != stored)
        {
            return false;
        }

        page = new OggPage(at, flags, granule, BinaryPrimitives.ReadUInt32LittleEndian(header[14..]),
            BinaryPrimitives.ReadUInt32LittleEndian(header[18..]), segments, bodyLength);
        return true;
    }

    /// <summary>The first page at or after <paramref name="from"/>; whether bytes that were no page (damage, garbage, a
    /// page cut short) had to be passed over to reach it, or to reach the file's end. Each place that starts like a page
    /// is tried, which can cost a page's CRC per byte of damage, so cancellation is checked as it goes.</summary>
    public static bool TryNext(ReadOnlySpan<byte> file, OggOffset from, int limit, CancellationToken ct, out OggPage page,
        out bool skippedDamage)
    {
        skippedDamage = false;
        var at = from.Value;
        var tries = 0;
        while (at < limit)
        {
            if (TryRead(file, new OggOffset(at), out page))
            {
                return true;
            }

            if (++tries % 256 == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            skippedDamage = true;
            var next = file[(at + 1)..limit].IndexOf("OggS"u8);
            if (next < 0)
            {
                break;
            }

            at += 1 + next;
        }

        page = default;
        return false;
    }
}

/// <summary>Ogg's CRC-32: polynomial 0x04C11DB7, not reflected, initial value 0, nothing XORed at the end, computed
/// over the page with its checksum field read as zeros.</summary>
internal static class OggCrc
{
    private static readonly uint[] Table = Build();

    public static uint Of(ReadOnlySpan<byte> page)
    {
        var crc = 0u;
        for (var i = 0; i < page.Length; i++)
        {
            var b = i is >= 22 and < 26 ? (byte)0 : page[i];
            crc = (crc << 8) ^ Table[(crc >> 24) ^ b];
        }

        return crc;
    }

    private static uint[] Build()
    {
        var table = new uint[256];
        for (var i = 0u; i < 256; i++)
        {
            var r = i << 24;
            for (var bit = 0; bit < 8; bit++)
            {
                r = (r & 0x80000000) != 0 ? (r << 1) ^ 0x04C11DB7 : r << 1;
            }

            table[i] = r;
        }

        return table;
    }
}
