namespace ZGF.Audio.Engine;

internal enum BlockKind
{
    Audio,

    /// <summary>The source ended before this block; it holds no frames.</summary>
    End,

    /// <summary>The source couldn't be read on; <see cref="Block.Why"/> says why.</summary>
    Failed,
}

/// <summary>Up to <see cref="Block.MostFrames"/> frames of one voice in stereo at the mixer's rate, stamped with what the
/// mixer needs to know whether to play them and where they are in the source.</summary>
internal sealed class Block
{
    public const int MostFrames = 1024;

    public readonly float[] Samples = new float[MostFrames * 2];

    public BlockKind Kind;

    /// <summary>The voice's epoch it was made for: a block of an older epoch (before a seek) is dropped.</summary>
    public int Epoch;

    /// <summary>The engine's format generation it was made for: a block made for another output rate is dropped.</summary>
    public int Generation;

    /// <summary>How many of its frames hold audio.</summary>
    public int Valid;

    /// <summary>Where its first frame is in the source, unwrapped (never going back at a loop), in ticks of
    /// 1/<see cref="Den"/> frame.</summary>
    public long Position;

    /// <summary>How far each frame moves through the source, in ticks.</summary>
    public long Step;

    public long Den;

    public string? Why;
}

/// <summary>One voice's blocks, from the decode worker (the only writer) to the mixer (the only reader). Each side moves
/// only its own index, published with release and read with acquire, so neither ever resets the other's.</summary>
internal sealed class Ring
{
    private readonly Block[] _blocks;
    private long _head;
    private long _tail;

    public Ring(int blocks)
    {
        _blocks = new Block[blocks];
        for (var i = 0; i < blocks; i++)
        {
            _blocks[i] = new Block();
        }
    }

    public int Capacity => _blocks.Length;

    public long Bytes => (long)_blocks.Length * Block.MostFrames * 2 * sizeof(float);

    /// <summary>How many blocks are written and not yet read; either side may ask, and the answer may be stale.</summary>
    public int Count => (int)(Volatile.Read(ref _head) - Volatile.Read(ref _tail));

    /// <summary>The block to write next, or null while the ring is full. Writer only.</summary>
    public Block? Writable()
    {
        var head = _head;
        if (head - Volatile.Read(ref _tail) >= _blocks.Length)
        {
            return null;
        }

        return _blocks[head % _blocks.Length];
    }

    /// <summary>Publishes the block <see cref="Writable"/> gave. Writer only.</summary>
    public void Written()
    {
        Volatile.Write(ref _head, _head + 1);
    }

    /// <summary>The block to read next, or null while there is none. Reader only.</summary>
    public Block? Readable()
    {
        var tail = _tail;
        if (Volatile.Read(ref _head) <= tail)
        {
            return null;
        }

        return _blocks[tail % _blocks.Length];
    }

    /// <summary>Gives back the block <see cref="Readable"/> gave. Reader only.</summary>
    public void Read()
    {
        Volatile.Write(ref _tail, _tail + 1);
    }
}
