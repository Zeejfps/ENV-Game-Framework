namespace ZGF.Audio.Decoding.Vorbis;

/// <summary>An audio packet's prefix (Vorbis I §4.3.1): its mode, its block size, and for a long block the shapes of
/// its neighbours' windows. Read by the timeline and by the decoder alike, so they agree on which packets count.</summary>
/// <param name="Mode">Its mode's index.</param>
/// <param name="Long">It is a long block.</param>
/// <param name="PreviousLong">The window's left side is long (a long block after a long block); false for a short.</param>
/// <param name="NextLong">The window's right side is long; false for a short block.</param>
internal readonly record struct VorbisPrefix(int Mode, bool Long, bool PreviousLong, bool NextLong)
{
    /// <summary>The most bytes a prefix spans: a type bit, 6 mode bits and two window flags.</summary>
    public const int MostBytes = 2;

    /// <summary>Reads a packet's prefix. False for a packet that isn't audio or ends inside its prefix, or names a mode
    /// that doesn't exist: such a packet is skipped, yielding nothing and leaving the overlap as it was (libvorbis'
    /// OV_ENOTAUDIO and OV_EBADPACKET).</summary>
    public static bool TryRead(ref BitReader reader, VorbisSetup setup, out VorbisPrefix prefix)
    {
        prefix = default;
        if (!reader.TryRead(1, out var type) || type != 0)
        {
            return false;
        }

        if (!reader.TryRead(Codebook.Ilog(setup.Modes.Count - 1), out var mode) || mode >= setup.Modes.Count)
        {
            return false;
        }

        var isLong = setup.Modes[(int)mode].Long;
        var previousLong = false;
        var nextLong = false;
        if (isLong && (!reader.TryReadFlag(out previousLong) || !reader.TryReadFlag(out nextLong)))
        {
            return false;
        }

        prefix = new VorbisPrefix((int)mode, isLong, previousLong, nextLong);
        return true;
    }

    /// <summary>Reads the prefix of a whole or partial packet's first bytes.</summary>
    public static bool TryRead(ReadOnlySpan<byte> packet, VorbisSetup setup, out VorbisPrefix prefix)
    {
        var reader = new BitReader(packet);
        return TryRead(ref reader, setup, out prefix);
    }

    public int BlockSize(VorbisSetup setup) => Long ? setup.LongBlock : setup.ShortBlock;
}
