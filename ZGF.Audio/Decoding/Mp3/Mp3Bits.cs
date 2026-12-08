using System.Buffers.Binary;

namespace ZGF.Audio.Decoding.Mp3;

/// <summary>Reads bits most significant first, as MPEG audio packs them. It reads a word at a time, so its bytes must
/// run at least <see cref="Padding"/> bytes past the last bit read; what is read past the data's end is for the caller
/// to notice, by <see cref="Position"/>.</summary>
internal ref struct Mp3Bits(ReadOnlySpan<byte> bytes, int position)
{
    public const int Padding = 4;

    private readonly ReadOnlySpan<byte> _bytes = bytes;

    /// <summary>The next bit to read, from the start of the bytes.</summary>
    public int Position = position;

    /// <summary>The next <paramref name="count"/> bits, 1 to 25, left where they are.</summary>
    public readonly uint Peek(int count)
    {
        var word = BinaryPrimitives.ReadUInt32BigEndian(_bytes[(Position >> 3)..]);
        return (word << (Position & 7)) >> (32 - count);
    }

    /// <summary>The next <paramref name="count"/> bits, 0 to 25.</summary>
    public uint Read(int count)
    {
        if (count == 0)
        {
            return 0;
        }

        var value = Peek(count);
        Position += count;
        return value;
    }

    public bool ReadFlag() => Read(1) != 0;

    public void Skip(int count) => Position += count;
}

/// <summary>A prefix code as a lookup table: the first <see cref="RootBits"/> bits index it, and a code longer than
/// that leads to a second table for the rest. Immutable.</summary>
internal sealed class HuffmanTable
{
    private const int RootBits = 8;

    // An entry is a value and the bits it takes at its level, (value << 8) | bits, or, for a code longer than the
    // root's bits, the complement of (offset << 5) | bits of its second table.
    private readonly int[] _entries;
    private readonly int _rootBits;

    private HuffmanTable(int[] entries, int rootBits)
    {
        _entries = entries;
        _rootBits = rootBits;
    }

    /// <summary>The table of <paramref name="codes"/> and their <paramref name="lengths"/>, in value order. For
    /// <paramref name="pairs"/> the index i is the pair (i / size, i % size), its value (x &lt;&lt; 4) | y; else the
    /// value is the index.</summary>
    public static HuffmanTable Build(ReadOnlySpan<ushort> codes, ReadOnlySpan<byte> lengths, int size, bool pairs = true)
    {
        var longest = 0;
        foreach (var length in lengths)
        {
            longest = Math.Max(longest, length);
        }

        var rootBits = Math.Min(RootBits, longest);
        var secondBits = new int[1 << rootBits];
        for (var i = 0; i < codes.Length; i++)
        {
            if (lengths[i] > rootBits)
            {
                var prefix = codes[i] >> (lengths[i] - rootBits);
                secondBits[prefix] = Math.Max(secondBits[prefix], lengths[i] - rootBits);
            }
        }

        var total = 1 << rootBits;
        var offsets = new int[1 << rootBits];
        for (var prefix = 0; prefix < secondBits.Length; prefix++)
        {
            if (secondBits[prefix] > 0)
            {
                offsets[prefix] = total;
                total += 1 << secondBits[prefix];
            }
        }

        var entries = new int[total];
        for (var prefix = 0; prefix < secondBits.Length; prefix++)
        {
            if (secondBits[prefix] > 0)
            {
                entries[prefix] = ~((offsets[prefix] << 5) | secondBits[prefix]);
            }
        }

        for (var i = 0; i < codes.Length; i++)
        {
            var value = pairs ? ((i / size) << 4) | (i % size) : i;
            int length = lengths[i];
            int code = codes[i];
            if (length <= rootBits)
            {
                var start = code << (rootBits - length);
                entries.AsSpan(start, 1 << (rootBits - length)).Fill((value << 8) | length);
            }
            else
            {
                var prefix = code >> (length - rootBits);
                var rest = length - rootBits;
                var bits = secondBits[prefix];
                var start = offsets[prefix] + ((code & ((1 << rest) - 1)) << (bits - rest));
                entries.AsSpan(start, 1 << (bits - rest)).Fill((value << 8) | rest);
            }
        }

        return new HuffmanTable(entries, rootBits);
    }

    /// <summary>Decodes one value from <paramref name="bits"/>.</summary>
    public int Decode(ref Mp3Bits bits)
    {
        var entry = _entries[bits.Peek(_rootBits)];
        if (entry < 0)
        {
            bits.Skip(_rootBits);
            var link = ~entry;
            entry = _entries[(link >> 5) + (int)bits.Peek(link & 31)];
        }

        bits.Skip(entry & 0xFF);
        return entry >> 8;
    }
}
