namespace ZGF.Audio.Decoding.Vorbis;

/// <summary>A Vorbis codebook (Vorbis I §3): a Huffman code over its entries and, where it has a lookup, each entry's
/// vector of <see cref="Dimensions"/> values. Immutable once read; shared by every decoder of a source.</summary>
internal sealed class Codebook
{
    private const int FastBits = 10;
    // Long loops check cancellation before each item past every whole CancelEvery done (not before the first), so a
    // cancelled open stops within that much work of one loop.
    private const int CancelEvery = 1 << 16;

    // Per index of the next FastBits bits (first bit read lowest): entry << 5 | length for codes up to FastBits long,
    // -1 where a longer code (or none) starts with those bits.
    private readonly int[] _fast;

    // Two slots a node, node 0 the root: 0 is no child, a positive value the child node, a negative one ~entry.
    private readonly int[] _tree;

    private readonly float[]? _values;

    private Codebook(int dimensions, int entries, bool empty, int[] fast, int[] tree, float[]? values)
    {
        Dimensions = dimensions;
        Entries = entries;
        IsEmpty = empty;
        _fast = fast;
        _tree = tree;
        _values = values;
    }

    public int Dimensions { get; }

    public int Entries { get; }

    /// <summary>No entry is used: nothing decodes from it.</summary>
    public bool IsEmpty { get; }

    /// <summary>It has a lookup (type 1 or 2), so its entries are vectors.</summary>
    public bool HasValues => _values != null;

    /// <summary>The vector of <paramref name="entry"/>, an entry <see cref="TryDecode"/> gave.</summary>
    public ReadOnlySpan<float> ValuesOf(int entry) => _values.AsSpan(entry * Dimensions, Dimensions);

    /// <summary>Reads one entry's code. At the packet's end it fails and the reader is ended (Vorbis I §3.3). From an
    /// empty book it fails and leaves the reader as it was, as libvorbis' vorbis_book_decode does: what reads next
    /// reads on. Every other code matches an entry, since setup refuses a code with codewords left over (but for one
    /// entry, which either bit selects).</summary>
    public bool TryDecode(ref BitReader reader, out int entry)
    {
        entry = 0;
        if (reader.Ended || IsEmpty)
        {
            return false;
        }

        var bits = reader.PeekPadded(32, out var available);
        var fast = _fast[bits & ((1 << FastBits) - 1)];
        if (fast >= 0)
        {
            var length = fast & 31;
            if (length <= available)
            {
                reader.TrySkip(length);
                entry = fast >> 5;
                return true;
            }

            reader.End();
            return false;
        }

        var node = 0;
        for (var depth = 0; depth < available; depth++)
        {
            var next = _tree[node * 2 + (int)((bits >> depth) & 1)];
            if (next == 0)
            {
                break;
            }

            if (next < 0)
            {
                reader.TrySkip(depth + 1);
                entry = ~next;
                return true;
            }

            node = next;
        }

        reader.End();
        return false;
    }

    /// <summary>Reads a codebook from the setup header (Vorbis I §3.2.1).</summary>
    /// <exception cref="AudioFormatException">It is malformed or the header ends inside it.</exception>
    /// <exception cref="AudioLimitException">Its tables would pass the budget.</exception>
    public static Codebook Read(ref BitReader reader, SourceBudget budget, CancellationToken ct)
    {
        if (Header.Read(ref reader, 24) != 0x564342)
        {
            throw new AudioFormatException("A Vorbis codebook's sync pattern is wrong.");
        }

        var dimensions = (int)Header.Read(ref reader, 16);
        var entries = (int)Header.Read(ref reader, 24);
        if (dimensions == 0 || entries == 0)
        {
            throw new AudioFormatException("A Vorbis codebook has no dimensions or no entries.");
        }

        var lengths = budget.Array<byte>(entries);
        var used = ReadLengths(ref reader, lengths, ct);

        var codes = budget.Array<uint>(entries);
        Assign(lengths, used, codes, ct);

        var nodes = Math.Max(1, used - 1);
        var tree = budget.Array<int>(nodes * 2L);
        var fast = budget.Array<int>(1 << FastBits);
        Build(lengths, codes, used, tree, fast, ct);
        budget.Free(codes);

        var values = ReadLookup(ref reader, dimensions, entries, budget, ct);
        budget.Free(lengths);
        budget.TakeObject();
        return new Codebook(dimensions, entries, used == 0, fast, tree, values);
    }

    // Codeword lengths, 0 for an unused entry; how many entries are used.
    internal static int ReadLengths(ref BitReader reader, byte[] lengths, CancellationToken ct)
    {
        var entries = lengths.Length;
        var used = 0;
        if (Header.ReadFlag(ref reader))
        {
            // Ordered: runs of entries of one length, each run one longer (at most 33 runs before a length passes 32).
            var entry = 0;
            var length = (int)Header.Read(ref reader, 5) + 1;
            while (entry < entries)
            {
                var count = (int)Header.Read(ref reader, Ilog(entries - entry));
                if (length > 32)
                {
                    throw new AudioFormatException("A Vorbis codebook's codewords run past 32 bits.");
                }

                if (count > entries - entry)
                {
                    throw new AudioFormatException("A Vorbis codebook's ordered lengths run past its entries.");
                }

                // Filled a block at a time, to check cancellation as the other forms do.
                used += count;
                while (count > 0)
                {
                    if (entry > 0 && entry % CancelEvery == 0)
                    {
                        ct.ThrowIfCancellationRequested();
                    }

                    var block = Math.Min(count, CancelEvery - entry % CancelEvery);
                    lengths.AsSpan(entry, block).Fill((byte)length);
                    entry += block;
                    count -= block;
                }

                length++;
            }

            return used;
        }

        var sparse = Header.ReadFlag(ref reader);
        if (reader.BitsLeft < (long)entries * (sparse ? 1 : 5))
        {
            throw new AudioFormatException("The Vorbis setup header ends inside a codebook.");
        }

        for (var i = 0; i < entries; i++)
        {
            if (i > 0 && i % CancelEvery == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            if (sparse && !Header.ReadFlag(ref reader))
            {
                continue;
            }

            lengths[i] = (byte)(Header.Read(ref reader, 5) + 1);
            used++;
        }

        return used;
    }

    // Vorbis I §3.2.1: each used entry, in order, takes the lowest codeword of its length left free. A code that runs
    // out of codewords is over-specified; one with codewords left over is under-specified, except a single entry of
    // length 1 (libvorbis sharedbook.c and the spec's erratum) and a book with no entry used at all (libvorbis takes
    // it; decoding from it ends the packet).
    internal static void Assign(byte[] lengths, int used, uint[] codes, CancellationToken ct)
    {
        if (used == 0)
        {
            return;
        }

        Span<uint> marker = stackalloc uint[33];
        for (var i = 0; i < lengths.Length; i++)
        {
            if (i > 0 && i % CancelEvery == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            int length = lengths[i];
            if (length == 0)
            {
                continue;
            }

            var entry = marker[length];
            if (length < 32 && (entry >> length) != 0)
            {
                throw new AudioFormatException("A Vorbis codebook's Huffman code is over-specified.");
            }

            codes[i] = entry;
            for (var j = length; j > 0; j--)
            {
                if ((marker[j] & 1) != 0)
                {
                    if (j == 1)
                    {
                        marker[1]++;
                    }
                    else
                    {
                        marker[j] = marker[j - 1] << 1;
                    }

                    break;
                }

                marker[j]++;
            }

            for (var j = length + 1; j < 33; j++)
            {
                if ((marker[j] >> 1) != entry)
                {
                    break;
                }

                entry = marker[j];
                marker[j] = marker[j - 1] << 1;
            }
        }

        if (used == 1)
        {
            foreach (var length in lengths)
            {
                if (length is not (0 or 1))
                {
                    throw new AudioFormatException("A Vorbis codebook's single entry isn't one bit long.");
                }
            }

            return;
        }

        for (var i = 1; i < 33; i++)
        {
            if ((marker[i] & (0xFFFFFFFFu >> (32 - i))) != 0)
            {
                throw new AudioFormatException("A Vorbis codebook's Huffman code is under-specified.");
            }
        }
    }

    internal static void Build(byte[] lengths, uint[] codes, int used, int[] tree, int[] fast, CancellationToken ct)
    {
        fast.AsSpan().Fill(-1);
        var nextNode = 1;
        for (var i = 0; i < lengths.Length; i++)
        {
            if (i > 0 && i % CancelEvery == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            int length = lengths[i];
            if (length == 0)
            {
                continue;
            }

            if (used == 1)
            {
                // Its one bit selects it whichever it is.
                tree[0] = ~i;
                tree[1] = ~i;
                fast.AsSpan().Fill(i << 5 | 1);
                return;
            }

            // The codeword's first bit read is its most significant.
            var code = codes[i];
            var reversed = 0u;
            for (var b = 0; b < length; b++)
            {
                reversed |= ((code >> (length - 1 - b)) & 1) << b;
            }

            if (length <= FastBits)
            {
                for (var index = reversed; index < (1u << FastBits); index += 1u << length)
                {
                    fast[index] = i << 5 | length;
                }
            }

            var node = 0;
            for (var b = 0; b < length - 1; b++)
            {
                var slot = node * 2 + (int)((reversed >> b) & 1);
                if (tree[slot] == 0)
                {
                    tree[slot] = nextNode++;
                }

                node = tree[slot];
            }

            tree[node * 2 + (int)((reversed >> (length - 1)) & 1)] = ~i;
        }
    }

    // Vorbis I §3.2.1, the lookup: every entry's vector, unpacked now.
    private static float[]? ReadLookup(ref BitReader reader, int dimensions, int entries, SourceBudget budget, CancellationToken ct)
    {
        var type = Header.Read(ref reader, 4);
        if (type == 0)
        {
            return null;
        }

        if (type > 2)
        {
            throw new AudioFormatException($"A Vorbis codebook has lookup type {type}.");
        }

        var minimum = Float32(Header.Read(ref reader, 32));
        var delta = Float32(Header.Read(ref reader, 32));
        var valueBits = (int)Header.Read(ref reader, 4) + 1;
        var sequenced = Header.ReadFlag(ref reader);
        long count = type == 1 ? Lookup1Values(entries, dimensions) : (long)entries * dimensions;
        if (reader.BitsLeft < count * valueBits)
        {
            throw new AudioFormatException("The Vorbis setup header ends inside a codebook's lookup.");
        }

        // Lookup 1 reads its few multiplicands first, each entry's vector picking from them by its number; lookup 2
        // gives each value its own, read as it is unpacked.
        var multiplicands = type == 1 ? ReadMultiplicands(ref reader, count, valueBits, budget, ct) : null;
        var values = budget.Array<float>((long)entries * dimensions);
        long done = 0;
        for (var entry = 0; entry < entries; entry++)
        {
            var last = 0f;
            long divisor = 1;
            for (var d = 0; d < dimensions; d++)
            {
                if (done > 0 && done % CancelEvery == 0)
                {
                    ct.ThrowIfCancellationRequested();
                }

                done++;
                uint multiplicand;
                if (multiplicands == null)
                {
                    multiplicand = Header.Read(ref reader, valueBits);
                }
                else
                {
                    multiplicand = multiplicands[entry / divisor % count];

                    // Once the divisor passes the entries, every later offset is 0; keep it from overflowing.
                    divisor = divisor > entries ? divisor : divisor * count;
                }

                var value = multiplicand * delta + minimum + last;
                if (sequenced)
                {
                    last = value;
                }

                values[(long)entry * dimensions + d] = value;
            }
        }

        if (multiplicands != null)
        {
            budget.Free(multiplicands);
        }

        return values;
    }

    /// <summary>Reads lookup 1's <paramref name="count"/> multiplicands, into an array taken from the budget.</summary>
    internal static uint[] ReadMultiplicands(ref BitReader reader, long count, int valueBits, SourceBudget budget, CancellationToken ct)
    {
        var multiplicands = budget.Array<uint>(count);
        for (var i = 0; i < count; i++)
        {
            if (i > 0 && i % CancelEvery == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            multiplicands[i] = Header.Read(ref reader, valueBits);
        }

        return multiplicands;
    }

    /// <summary>The greatest r with r^dimensions at most entries (Vorbis I §9.2.3).</summary>
    public static long Lookup1Values(int entries, int dimensions)
    {
        var r = (long)Math.Floor(Math.Pow(entries, 1.0 / dimensions));
        while (PowerAtMost(r + 1, dimensions, entries))
        {
            r++;
        }

        while (r > 1 && !PowerAtMost(r, dimensions, entries))
        {
            r--;
        }

        return Math.Max(r, 1);
    }

    private static bool PowerAtMost(long value, int exponent, long limit)
    {
        long power = 1;
        for (var i = 0; i < exponent; i++)
        {
            power *= value;
            if (power > limit)
            {
                return false;
            }

            if (value == 1)
            {
                return true;
            }
        }

        return true;
    }

    /// <summary>Vorbis I §9.2.2: 21 bits of mantissa, 10 of exponent biased by 788, a sign.</summary>
    public static float Float32(uint bits)
    {
        var mantissa = (double)(bits & 0x1FFFFF);
        var exponent = (int)((bits & 0x7FE00000) >> 21);
        var value = Math.ScaleB(mantissa, exponent - 788);
        return (float)((bits & 0x80000000) != 0 ? -value : value);
    }

    /// <summary>The bits needed to hold <paramref name="value"/> (Vorbis I §9.2.1): 0 for 0.</summary>
    public static int Ilog(long value) => value <= 0 ? 0 : 64 - (int)long.LeadingZeroCount(value);
}

/// <summary>Reads header fields, where running out of packet means the header is malformed.</summary>
internal static class Header
{
    public static uint Read(ref BitReader reader, int bits)
    {
        if (!reader.TryRead(bits, out var value))
        {
            throw new AudioFormatException("A Vorbis header ends early.");
        }

        return value;
    }

    public static bool ReadFlag(ref BitReader reader) => Read(ref reader, 1) != 0;
}
