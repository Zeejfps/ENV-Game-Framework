using System.Buffers.Binary;

namespace ZGF.Audio.Tests;

/// <summary>One Ogg page as a test writes it: any field may be set wrong on purpose.</summary>
internal sealed record TestPage(uint Serial, uint Sequence, byte Flags, long Granule, byte[] Lacing, byte[] Body)
{
    public const byte Continued = 1;
    public const byte Bos = 2;
    public const byte Eos = 4;

    /// <summary>The stream structure version: 0 is the only one there is.</summary>
    public byte Version { get; init; }

    /// <summary>Its bytes, with its CRC computed here (independently of the decoder's) unless
    /// <paramref name="badCrc"/>.</summary>
    public byte[] Bytes(bool badCrc = false)
    {
        var bytes = new byte[27 + Lacing.Length + Body.Length];
        "OggS"u8.CopyTo(bytes);
        bytes[4] = Version;
        bytes[5] = Flags;
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(6), Granule);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(14), Serial);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(18), Sequence);
        bytes[26] = (byte)Lacing.Length;
        Lacing.CopyTo(bytes, 27);
        Body.CopyTo(bytes, 27 + Lacing.Length);
        var crc = TestCrc(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(22), badCrc ? crc ^ 1 : crc);
        return bytes;
    }

    // Bit by bit, so it shares nothing with the decoder's table.
    private static uint TestCrc(byte[] bytes)
    {
        var crc = 0u;
        foreach (var b in bytes)
        {
            crc ^= (uint)b << 24;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 0x80000000) != 0 ? (crc << 1) ^ 0x04C11DB7 : crc << 1;
            }
        }

        return crc;
    }
}

/// <summary>Writes Ogg streams for tests.</summary>
internal static class OggBuild
{
    /// <summary>A Vorbis identification packet as far as finding the stream needs (its first bytes).</summary>
    public static byte[] VorbisId() => Packet(30, 0x01, "vorbis"u8);

    public static byte[] OpusHead() => Packet(19, (byte)'O', "pusHead"u8);

    /// <summary>A packet of <paramref name="length"/> bytes starting with <paramref name="first"/> and
    /// <paramref name="then"/>, the rest counting up.</summary>
    public static byte[] Packet(int length, byte first, ReadOnlySpan<byte> then = default)
    {
        var packet = new byte[length];
        for (var i = 0; i < length; i++)
        {
            packet[i] = (byte)(i * 7 + 3);
        }

        if (length > 0)
        {
            packet[0] = first;
            then.CopyTo(packet.AsSpan(1));
        }

        return packet;
    }

    /// <summary>Lays <paramref name="packets"/> out in pages of at most <paramref name="segmentsPerPage"/> lacing
    /// values, starting a new page after each packet in <paramref name="breakAfter"/>. The first page is BOS, the last
    /// EOS (unless <paramref name="eos"/> is false); a page's granule is <paramref name="granuleOf"/> of the last packet
    /// ending on it (by default its index), -1 where none ends.</summary>
    public static List<TestPage> Stream(uint serial, IReadOnlyList<byte[]> packets, int segmentsPerPage = 255,
        IReadOnlySet<int>? breakAfter = null, Func<int, long>? granuleOf = null, bool eos = true)
    {
        granuleOf ??= i => i;
        var pages = new List<TestPage>();
        var lacing = new List<byte>();
        var body = new List<byte>();
        var continued = false;
        var lastEnded = -1;

        void Flush(bool nextContinues)
        {
            var flags = (byte)((pages.Count == 0 ? TestPage.Bos : 0) | (continued ? TestPage.Continued : 0));
            pages.Add(new TestPage(serial, (uint)pages.Count, flags, lastEnded >= 0 ? granuleOf(lastEnded) : -1,
                lacing.ToArray(), body.ToArray()));
            lacing.Clear();
            body.Clear();
            continued = nextContinues;
            lastEnded = -1;
        }

        for (var p = 0; p < packets.Count; p++)
        {
            var packet = packets[p];
            var at = 0;
            while (true)
            {
                if (lacing.Count == segmentsPerPage)
                {
                    Flush(nextContinues: lacing[^1] == 255);
                }

                var lace = Math.Min(255, packet.Length - at);
                lacing.Add((byte)lace);
                body.AddRange(packet.AsSpan(at, lace));
                at += lace;
                if (lace < 255)
                {
                    break;
                }
            }

            lastEnded = p;
            if (breakAfter != null && breakAfter.Contains(p) && p < packets.Count - 1)
            {
                Flush(nextContinues: false);
            }
        }

        Flush(nextContinues: false);
        if (eos)
        {
            pages[^1] = pages[^1] with { Flags = (byte)(pages[^1].Flags | TestPage.Eos) };
        }

        return pages;
    }

    public static byte[] File(IEnumerable<TestPage> pages) => Concat(pages.Select(p => p.Bytes()));

    public static byte[] Concat(IEnumerable<byte[]> parts) => parts.SelectMany(p => p).ToArray();

    /// <summary>A plain Vorbis stream: the identification packet on its own page, then <paramref name="packets"/>.</summary>
    public static List<TestPage> Vorbis(uint serial, params byte[][] packets)
    {
        return Stream(serial, [VorbisId(), .. packets], breakAfter: new HashSet<int> { 0 });
    }

    public static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Vorbis", name);
}
