namespace ZGF.Audio.Decoding.Vorbis;

/// <summary>Reads a Vorbis packet's bits, least significant first. Reading past the packet's end fails and leaves the
/// reader at end-of-packet for good: every later read fails too, a zero-bit read included; no value is ever made up.</summary>
internal ref struct BitReader
{
    private readonly ReadOnlySpan<byte> _data;
    private long _bit;
    private bool _ended;

    public BitReader(ReadOnlySpan<byte> data)
    {
        _data = data;
    }

    /// <summary>A read has run past the end.</summary>
    public readonly bool Ended => _ended;

    /// <summary>The bits not yet read; 0 once ended.</summary>
    public readonly long BitsLeft => _ended ? 0 : _data.Length * 8L - _bit;

    /// <summary>Reads <paramref name="bits"/> bits, 0 to 32.</summary>
    public bool TryRead(int bits, out uint value)
    {
        if (bits is < 0 or > 32)
        {
            throw new ArgumentOutOfRangeException(nameof(bits), bits, "A read is 0 to 32 bits.");
        }

        value = 0;
        if (_ended)
        {
            return false;
        }

        if (bits > BitsLeft)
        {
            _ended = true;
            return false;
        }

        value = (uint)(Peek(bits) & Mask(bits));
        _bit += bits;
        return true;
    }

    public bool TryReadFlag(out bool flag)
    {
        var ok = TryRead(1, out var bit);
        flag = bit != 0;
        return ok;
    }

    /// <summary>The next <paramref name="bits"/> bits (up to 32) without moving, those past the end read as zeros;
    /// <paramref name="available"/> says how many are real. For a Huffman lookup, which then <see cref="TrySkip"/>s
    /// the code's length.</summary>
    public readonly uint PeekPadded(int bits, out int available)
    {
        available = (int)Math.Min(bits, BitsLeft);
        return available == 0 ? 0 : (uint)(Peek(available) & Mask(available));
    }

    /// <summary>Moves past <paramref name="bits"/> bits; past the end it fails and the reader is ended.</summary>
    public bool TrySkip(int bits)
    {
        if (_ended)
        {
            return false;
        }

        if (bits > BitsLeft)
        {
            _ended = true;
            return false;
        }

        _bit += bits;
        return true;
    }

    /// <summary>Marks the packet ended, as a code matching no entry does.</summary>
    public void End()
    {
        _ended = true;
    }

    private static ulong Mask(int bits) => bits == 64 ? ulong.MaxValue : (1UL << bits) - 1;

    // Up to 32 bits from _bit, which callers have checked are within the data; bytes past the end are zeros. With
    // eight bytes left it reads them as one word (shift + 32 bits fit in 64), else byte by byte.
    private readonly ulong Peek(int bits)
    {
        var at = (int)(_bit >> 3);
        var shift = (int)(_bit & 7);
        if (at + sizeof(ulong) <= _data.Length)
        {
            return System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(_data[at..]) >> shift;
        }

        var needed = (shift + bits + 7) >> 3;
        ulong word = 0;
        for (var i = 0; i < needed && at + i < _data.Length; i++)
        {
            word |= (ulong)_data[at + i] << (8 * i);
        }

        return word >> shift;
    }
}
