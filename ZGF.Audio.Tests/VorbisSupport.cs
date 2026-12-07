using System.Buffers.Binary;

namespace ZGF.Audio.Tests;

/// <summary>Writes bits least significant first, as Vorbis packs them.</summary>
internal sealed class BitWriter
{
    private readonly List<byte> _bytes = [];
    private int _bit;

    public BitWriter Write(ulong value, int bits)
    {
        for (var i = 0; i < bits; i++)
        {
            if (_bit % 8 == 0)
            {
                _bytes.Add(0);
            }

            if (((value >> i) & 1) != 0)
            {
                _bytes[^1] |= (byte)(1 << (_bit % 8));
            }

            _bit++;
        }

        return this;
    }

    public BitWriter Flag(bool flag) => Write(flag ? 1u : 0u, 1);

    /// <summary>Writes what <paramref name="more"/> writes, in a chain.</summary>
    public BitWriter Also(Action<BitWriter> more)
    {
        more(this);
        return this;
    }

    /// <summary>A Huffman codeword: its most significant bit is read first.</summary>
    public BitWriter Code(uint code, int length)
    {
        for (var i = length - 1; i >= 0; i--)
        {
            Write((code >> i) & 1, 1);
        }

        return this;
    }

    public BitWriter Bytes(ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
        {
            Write(b, 8);
        }

        return this;
    }

    public int BitCount => _bit;

    public byte[] ToArray() => _bytes.ToArray();
}

/// <summary>A codebook as a test writes it. Lengths of 0 are unused entries (written sparse).</summary>
internal sealed record TestBook(int Dimensions, int[] Lengths)
{
    public bool Ordered { get; init; }
    public bool Sparse { get; init; }
    public int Lookup { get; init; }
    public uint Minimum { get; init; }
    public uint Delta { get; init; } = VorbisBuild.Float(1, 0);
    public int ValueBits { get; init; } = 1;
    public bool Sequenced { get; init; }
    public uint[] Multiplicands { get; init; } = [];

    /// <summary>Writes the book in place of the fields above, for books no field can describe.</summary>
    public Action<BitWriter>? Raw { get; init; }

    public void WriteTo(BitWriter w)
    {
        if (Raw != null)
        {
            Raw(w);
            return;
        }

        w.Write(0x564342, 24).Write((uint)Dimensions, 16).Write((uint)Lengths.Length, 24);
        w.Flag(Ordered);
        if (Ordered)
        {
            var entry = 0;
            var length = Lengths[0];
            w.Write((uint)(length - 1), 5);
            while (entry < Lengths.Length)
            {
                var count = 0;
                while (entry + count < Lengths.Length && Lengths[entry + count] == length)
                {
                    count++;
                }

                w.Write((uint)count, VorbisBuild.Ilog(Lengths.Length - entry));
                entry += count;
                length++;
            }
        }
        else
        {
            var sparse = Sparse || Lengths.Contains(0);
            w.Flag(sparse);
            foreach (var length in Lengths)
            {
                if (sparse)
                {
                    w.Flag(length > 0);
                    if (length == 0)
                    {
                        continue;
                    }
                }

                w.Write((uint)(length - 1), 5);
            }
        }

        w.Write((uint)Lookup, 4);
        if (Lookup is 1 or 2)
        {
            w.Write(Minimum, 32).Write(Delta, 32).Write((uint)(ValueBits - 1), 4).Flag(Sequenced);
            foreach (var m in Multiplicands)
            {
                w.Write(m, ValueBits);
            }
        }
    }
}

/// <summary>A floor 1: per class its dimensions, subclass bits, masterbook (-1 none) and subclass books (-1 none).</summary>
internal sealed record TestFloor(int[] PartitionClasses, (int Dimensions, int Subclasses, int Masterbook, int[] Books)[] Classes,
    int Multiplier, int RangeBits, int[] Xs)
{
    public int Type { get; init; } = 1;

    public void WriteTo(BitWriter w)
    {
        w.Write((uint)Type, 16);
        if (Type != 1)
        {
            return;
        }

        w.Write((uint)PartitionClasses.Length, 5);
        foreach (var c in PartitionClasses)
        {
            w.Write((uint)c, 4);
        }

        foreach (var c in Classes)
        {
            w.Write((uint)(c.Dimensions - 1), 3).Write((uint)c.Subclasses, 2);
            if (c.Subclasses > 0)
            {
                w.Write((uint)c.Masterbook, 8);
            }

            foreach (var book in c.Books)
            {
                w.Write((uint)(book + 1), 8);
            }
        }

        w.Write((uint)(Multiplier - 1), 2).Write((uint)RangeBits, 4);
        foreach (var x in Xs)
        {
            w.Write((uint)x, RangeBits);
        }
    }
}

/// <summary>A residue: per classification, the books of its 8 passes (-1 none).</summary>
internal sealed record TestResidue(int Type, int Begin, int End, int PartitionSize, int Classbook, int[][] Books)
{
    public void WriteTo(BitWriter w)
    {
        w.Write((uint)Type, 16).Write((uint)Begin, 24).Write((uint)End, 24).Write((uint)(PartitionSize - 1), 24);
        w.Write((uint)(Books.Length - 1), 6).Write((uint)Classbook, 8);
        foreach (var books in Books)
        {
            var cascade = 0;
            for (var pass = 0; pass < 8; pass++)
            {
                if (books[pass] >= 0)
                {
                    cascade |= 1 << pass;
                }
            }

            w.Write((uint)(cascade & 7), 3).Flag(cascade > 7);
            if (cascade > 7)
            {
                w.Write((uint)(cascade >> 3), 5);
            }
        }

        foreach (var books in Books)
        {
            foreach (var book in books)
            {
                if (book >= 0)
                {
                    w.Write((uint)book, 8);
                }
            }
        }
    }
}

/// <summary>A mapping of type 0.</summary>
internal sealed record TestMapping((int Magnitude, int Angle)[] Coupling, int[] Mux, (int Floor, int Residue)[] Submaps)
{
    public int Reserved { get; init; }

    public void WriteTo(BitWriter w, int channels)
    {
        w.Write(0, 16).Flag(Submaps.Length > 1);
        if (Submaps.Length > 1)
        {
            w.Write((uint)(Submaps.Length - 1), 4);
        }

        w.Flag(Coupling.Length > 0);
        if (Coupling.Length > 0)
        {
            w.Write((uint)(Coupling.Length - 1), 8);
            var bits = VorbisBuild.Ilog(channels - 1);
            foreach (var (magnitude, angle) in Coupling)
            {
                w.Write((uint)magnitude, bits).Write((uint)angle, bits);
            }
        }

        w.Write((uint)Reserved, 2);
        if (Submaps.Length > 1)
        {
            foreach (var m in Mux)
            {
                w.Write((uint)m, 4);
            }
        }

        foreach (var (floor, residue) in Submaps)
        {
            w.Write(0, 8).Write((uint)floor, 8).Write((uint)residue, 8);
        }
    }
}

/// <summary>A whole setup header as a test writes it.</summary>
internal sealed record TestSetup(TestBook[] Books, TestFloor[] Floors, TestResidue[] Residues, TestMapping[] Mappings,
    (bool Long, int Mapping)[] Modes)
{
    public int Channels { get; init; } = 1;
    public uint WindowType { get; init; }
    public bool Framing { get; init; } = true;

    public byte[] Packet()
    {
        var w = new BitWriter().Bytes("\x05vorbis"u8);
        w.Write((uint)(Books.Length - 1), 8);
        foreach (var book in Books)
        {
            book.WriteTo(w);
        }

        w.Write(0, 6).Write(0, 16);
        w.Write((uint)(Floors.Length - 1), 6);
        foreach (var floor in Floors)
        {
            floor.WriteTo(w);
        }

        w.Write((uint)(Residues.Length - 1), 6);
        foreach (var residue in Residues)
        {
            residue.WriteTo(w);
        }

        w.Write((uint)(Mappings.Length - 1), 6);
        foreach (var mapping in Mappings)
        {
            mapping.WriteTo(w, Channels);
        }

        w.Write((uint)(Modes.Length - 1), 6);
        foreach (var (isLong, mapping) in Modes)
        {
            w.Flag(isLong).Write(WindowType, 16).Write(0, 16).Write((uint)mapping, 8);
        }

        w.Flag(Framing);
        return w.ToArray();
    }
}

/// <summary>Writes Vorbis headers and streams for tests.</summary>
internal static class VorbisBuild
{
    /// <summary>A setup that reads: one two-entry vector book, an empty floor, a residue of no passes, one short mode.</summary>
    public static TestSetup Minimal(int channels = 1) => new(
        [new TestBook(1, [1, 1]) { Lookup = 1, Multiplicands = [0, 1] }],
        [new TestFloor([], [], 1, 8, [])],
        [new TestResidue(0, 0, 0, 1, 0, [[-1, -1, -1, -1, -1, -1, -1, -1]])],
        [new TestMapping([], new int[channels], [(0, 0)])],
        [(false, 0)]) { Channels = channels };

    public static byte[] Id(int channels = 1, uint rate = 44100, int shortExponent = 8, int longExponent = 11)
    {
        var id = new byte[30];
        "\x01vorbis"u8.CopyTo(id);
        id[11] = (byte)channels;
        BinaryPrimitives.WriteUInt32LittleEndian(id.AsSpan(12), rate);
        id[28] = (byte)(shortExponent | longExponent << 4);
        id[29] = 1;
        return id;
    }

    public static byte[] Comment() => new BitWriter().Bytes("\x03vorbis"u8).Write(0, 32).Write(0, 32).Flag(true).ToArray();

    /// <summary>The headers laid out as encoders do: the identification page, then comment and setup on one page, then
    /// <paramref name="audio"/> from a fresh page.</summary>
    public static byte[] File(byte[] id, byte[] setup, params byte[][] audio)
    {
        audio = audio.Length == 0 ? [[0]] : audio;
        var pages = OggBuild.Stream(1, [id, Comment(), setup, .. audio], breakAfter: new HashSet<int> { 0, 2 },
            granuleOf: i => i <= 2 ? 0 : i * 64);
        return OggBuild.File(pages);
    }

    public static byte[] File(TestSetup setup, params byte[][] audio) => File(Id(setup.Channels), setup.Packet(), audio);

    /// <summary>A float as Vorbis packs it: <paramref name="mantissa"/> times 2 to <paramref name="exponent"/>.</summary>
    public static uint Float(int mantissa, int exponent)
    {
        var sign = mantissa < 0 ? 0x80000000u : 0;
        return sign | (uint)(exponent + 788) << 21 | (uint)Math.Abs(mantissa);
    }

    public static int Ilog(long value) => value <= 0 ? 0 : 64 - (int)long.LeadingZeroCount(value);
}
