namespace ZGF.Audio.Decoding.Vorbis;

/// <summary>A floor of type 1 (Vorbis I §7.2): the piecewise-linear spectral envelope's setup. Immutable: its arrays
/// are its own and never handed out but as read-only spans.</summary>
internal sealed partial class Floor1
{
    public const int MostValues = 65;

    private Floor1(int[] partitionClasses, int[] classDimensions, int[] classSubclasses, int[] classMasterbooks,
        int[][] subclassBooks, int multiplier, int[] xs, int[] lowNeighbors, int[] highNeighbors, int[] sorted)
    {
        PartitionClasses = partitionClasses;
        ClassDimensions = classDimensions;
        ClassSubclasses = classSubclasses;
        ClassMasterbooks = classMasterbooks;
        SubclassBooks = subclassBooks;
        Multiplier = multiplier;
        _xs = xs;
        LowNeighbors = lowNeighbors;
        HighNeighbors = highNeighbors;
        Sorted = sorted;
    }

    private readonly int[] _xs;

    /// <summary>How many values a curve has, at most <see cref="MostValues"/>.</summary>
    public int Values => _xs.Length;

    /// <summary>The X of each value, in the order read: 0, then the range, then each partition's.</summary>
    public ReadOnlySpan<int> Xs => _xs;

    /// <summary>1 to 4.</summary>
    public int Multiplier { get; }

    /// <summary>The Y range a value spans at this multiplier: 256, 128, 86 or 64.</summary>
    public int Range => Multiplier switch
    {
        1 => 256,
        2 => 128,
        3 => 86,
        _ => 64,
    };

    private int[] PartitionClasses { get; }

    private int[] ClassDimensions { get; }

    private int[] ClassSubclasses { get; }

    // Per class, its masterbook; -1 where it has no subclasses.
    private int[] ClassMasterbooks { get; }

    // Per class, per subclass, its book; -1 for none (the value is 0).
    private int[][] SubclassBooks { get; }

    // Per value from 2 on, the earlier value whose X is the nearest below and above its own (Vorbis I §9.2.4, 9.2.5).
    private int[] LowNeighbors { get; }

    private int[] HighNeighbors { get; }

    // The values' indices in order of X.
    private int[] Sorted { get; }

    /// <summary>Reads a floor 1 from the setup header, making what it holds through <paramref name="budget"/>.</summary>
    /// <exception cref="AudioFormatException">It is malformed.</exception>
    /// <exception cref="AudioLimitException">It would pass the budget.</exception>
    public static Floor1 Read(ref BitReader reader, int codebooks, SourceBudget budget)
    {
        var partitions = (int)Header.Read(ref reader, 5);
        var partitionClasses = budget.Array<int>(partitions);
        var maxClass = -1;
        for (var i = 0; i < partitions; i++)
        {
            partitionClasses[i] = (int)Header.Read(ref reader, 4);
            maxClass = Math.Max(maxClass, partitionClasses[i]);
        }

        var classes = maxClass + 1;
        var dimensions = budget.Array<int>(classes);
        var subclasses = budget.Array<int>(classes);
        var masterbooks = budget.Array<int>(classes);
        var subclassBooks = budget.References<int[]>(classes);
        for (var c = 0; c < classes; c++)
        {
            dimensions[c] = (int)Header.Read(ref reader, 3) + 1;
            subclasses[c] = (int)Header.Read(ref reader, 2);
            masterbooks[c] = -1;
            if (subclasses[c] > 0)
            {
                masterbooks[c] = Book(Header.Read(ref reader, 8), codebooks);
            }

            subclassBooks[c] = budget.Array<int>(1 << subclasses[c]);
            for (var j = 0; j < subclassBooks[c].Length; j++)
            {
                var book = (int)Header.Read(ref reader, 8) - 1;
                subclassBooks[c][j] = book < 0 ? -1 : Book((uint)book, codebooks);
            }
        }

        var multiplier = (int)Header.Read(ref reader, 2) + 1;
        var rangeBits = (int)Header.Read(ref reader, 4);
        Span<int> read = stackalloc int[MostValues];
        read[0] = 0;
        read[1] = 1 << rangeBits;
        var count = 2;
        foreach (var c in partitionClasses)
        {
            for (var j = 0; j < dimensions[c]; j++)
            {
                if (count == MostValues)
                {
                    throw new AudioFormatException($"A Vorbis floor has more than {MostValues} values.");
                }

                var x = (int)Header.Read(ref reader, rangeBits);
                if (read[..count].Contains(x))
                {
                    throw new AudioFormatException("A Vorbis floor gives one X twice.");
                }

                read[count++] = x;
            }
        }

        var xs = budget.Array<int>(count);
        read[..count].CopyTo(xs);
        var low = budget.Array<int>(count);
        var high = budget.Array<int>(count);
        for (var i = 2; i < count; i++)
        {
            low[i] = 0;
            high[i] = 1;
            for (var j = 0; j < i; j++)
            {
                if (xs[j] < xs[i] && xs[j] > xs[low[i]])
                {
                    low[i] = j;
                }

                if (xs[j] > xs[i] && xs[j] < xs[high[i]])
                {
                    high[i] = j;
                }
            }
        }

        // The indices in order of X (all different): insertion sort, at most 65 of them.
        var sorted = budget.Array<int>(count);
        for (var i = 0; i < count; i++)
        {
            var at = i;
            while (at > 0 && xs[sorted[at - 1]] > xs[i])
            {
                sorted[at] = sorted[at - 1];
                at--;
            }

            sorted[at] = i;
        }

        budget.TakeObject();
        return new Floor1(partitionClasses, dimensions, subclasses, masterbooks, subclassBooks, multiplier, xs, low, high, sorted);
    }

    private static int Book(uint index, int codebooks)
    {
        if (index >= codebooks)
        {
            throw new AudioFormatException("A Vorbis floor names a codebook that doesn't exist.");
        }

        return (int)index;
    }
}
