using System.Runtime.CompilerServices;

namespace ZGF.Audio.Decoding;

/// <summary>The memory a source may hold once, for all its voices (setup, tables, seek anchors), and the most opening it
/// may hold at a time, from finding its stream on. What opening allocates is made through it: each array or object is taken from the budget before
/// it is made, its header counted, and a temporary one is given back after.</summary>
internal sealed class SourceBudget(long most)
{
    /// <summary>What an array costs beyond its items: the object header, the type, the length (64-bit).</summary>
    public const int ArrayOverhead = 24;

    /// <summary>What a small object (a setup part, a reader) is counted as: more than any of them holds.</summary>
    public const int ObjectBytes = 128;

    private long _held;

    /// <summary>What is held now.</summary>
    public long Held => _held;

    /// <summary>The most held at once so far.</summary>
    public long Peak { get; private set; }

    /// <summary>All ever taken, given back or not.</summary>
    public long Taken { get; private set; }

    /// <summary>Takes <paramref name="count"/> items of <paramref name="size"/> bytes.</summary>
    /// <exception cref="AudioLimitException">They would pass the budget.</exception>
    public void Take(long count, int size)
    {
        if (count < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, null);
        }

        // Past the largest array is past any budget, whatever the caller allows.
        if (count > System.Array.MaxLength || (Int128)count * size > most - _held)
        {
            throw new AudioLimitException(AudioLimit.SourceMemory, "The stream needs more memory than allowed.");
        }

        TakeBytes(count * size);
    }

    public void Give(long count, int size)
    {
        _held -= count * size;
    }

    /// <summary>A new array of <paramref name="count"/> values (structs, references inside them counted at their
    /// size), taken first.</summary>
    /// <exception cref="AudioLimitException">It would pass the budget.</exception>
    public T[] Array<T>(long count)
        where T : struct
    {
        TakeArray(count, Unsafe.SizeOf<T>());
        return new T[count];
    }

    /// <summary>A new array of <paramref name="count"/> references, all null until filled, taken first.</summary>
    /// <exception cref="AudioLimitException">It would pass the budget.</exception>
    public T[] References<T>(long count)
        where T : class
    {
        TakeArray(count, IntPtr.Size);
        return new T[count];
    }

    /// <summary>A copy of <paramref name="array"/> twice as long (at least 16), taken before it is made; the old one is
    /// given back after copying, so both are held at once.</summary>
    /// <exception cref="AudioLimitException">It would pass the budget.</exception>
    public T[] Grow<T>(T[] array)
        where T : struct
    {
        var bigger = Array<T>(Math.Max(16, (long)array.Length * 2));
        array.CopyTo(bigger, 0);
        Free(array);
        return bigger;
    }

    /// <summary>Gives back an array made by <see cref="Array{T}"/> that is no longer held.</summary>
    public void Free<T>(T[] array)
        where T : struct
    {
        _held -= ArrayBytes(array.Length, Unsafe.SizeOf<T>());
    }

    /// <summary>Takes what a small object is counted as, before it is made.</summary>
    /// <exception cref="AudioLimitException">It would pass the budget.</exception>
    public void TakeObject() => Take(1, ObjectBytes);

    private void TakeArray(long count, int size)
    {
        if (count < 0 || count > System.Array.MaxLength)
        {
            throw new AudioLimitException(AudioLimit.SourceMemory, "The stream needs more memory than allowed.");
        }

        var bytes = ArrayBytes(count, size);
        if (bytes > most - _held)
        {
            throw new AudioLimitException(AudioLimit.SourceMemory, "The stream needs more memory than allowed.");
        }

        TakeBytes(bytes);
    }

    private void TakeBytes(long bytes)
    {
        _held += bytes;
        Taken += bytes;
        Peak = Math.Max(Peak, _held);
    }

    private static long ArrayBytes(long count, int size) => ArrayOverhead + (count * size + 7) / 8 * 8;
}
