namespace ZGF.Audio.Engine;

/// <summary>Hands the newest value of <typeparamref name="T"/> from one writer thread to one reader thread without either
/// waiting: three copies, the writer's (back), the reader's (front) and one between them (middle). The writer fills its
/// copy and swaps it with the middle; the reader, when the middle is fresh, swaps its copy with the middle. Each swap is
/// one <see cref="Interlocked.Exchange(ref int, int)"/> on a word holding the middle's index and a fresh bit, a full
/// fence either way, so what the writer wrote before publishing is seen by the reader after taking, on ARM64 as on x64.
/// Neither side ever touches the copy the other holds, and the newest value always wins.</summary>
internal sealed class TripleBuffer<T> where T : struct
{
    private const int Fresh = 4;
    private const int IndexMask = 3;

    private readonly T[] _copies = new T[3];
    private int _middle = 1;
    private int _back;
    private int _front = 2;

    /// <summary>The writer's copy, to fill before <see cref="Publish"/>. Writer only.</summary>
    public ref T Back => ref _copies[_back];

    /// <summary>The reader's copy, as of its last <see cref="TryTake"/>. Reader only.</summary>
    public ref readonly T Front => ref _copies[_front];

    /// <summary>Makes the back copy the newest. Writer only.</summary>
    public void Publish()
    {
        var previous = Interlocked.Exchange(ref _middle, _back | Fresh);
        _back = previous & IndexMask;
    }

    /// <summary>Makes <see cref="Front"/> the newest published copy, if one was published since the last take. Reader
    /// only.</summary>
    public bool TryTake()
    {
        if ((Volatile.Read(ref _middle) & Fresh) == 0)
        {
            return false;
        }

        var previous = Interlocked.Exchange(ref _middle, _front);
        _front = previous & IndexMask;
        return true;
    }

    /// <summary>Puts every copy back to <paramref name="value"/>. Only while neither side uses it.</summary>
    public void Reset(T value)
    {
        _copies[0] = value;
        _copies[1] = value;
        _copies[2] = value;
        _back = 0;
        _middle = 1;
        _front = 2;
    }
}
