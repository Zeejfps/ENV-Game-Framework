namespace ZGF.Audio.Decoding.Vorbis;

/// <summary>A residue's setup (Vorbis I §8): type 0, 1 or 2. Immutable: its books are its own.</summary>
internal sealed partial class Residue
{
    private Residue(int type, int begin, int end, int partitionSize, int classifications, int classbook, int classwords,
        int stages, int[][] books)
    {
        Type = type;
        Begin = begin;
        End = end;
        PartitionSize = partitionSize;
        Classifications = classifications;
        Classbook = classbook;
        Classwords = classwords;
        Stages = stages;
        Books = books;
    }

    public int Type { get; }

    public int Begin { get; }

    public int End { get; }

    public int PartitionSize { get; }

    public int Classifications { get; }

    /// <summary>Decodes partition classes, a scalar per codeword: any lookup type.</summary>
    public int Classbook { get; }

    /// <summary>How many classbook words name partition classes: Classifications to the classbook's Dimensions (at most
    /// its entries). A larger word names none.</summary>
    public int Classwords { get; }

    /// <summary>The passes up to the last any classification has a book in: 0 to 8. A residue of 0 reads nothing
    /// (libvorbis res0.c), not even its classwords.</summary>
    public int Stages { get; }

    // Per classification, per pass 0 to 7, the stage book giving vectors; -1 where the pass has none.
    private int[][] Books { get; }

    /// <summary>The stage book of a classification's pass; -1 where the pass has none.</summary>
    public int Book(int classification, int pass) => Books[classification][pass];

    /// <summary>Reads a residue from the setup header, making what it holds through <paramref name="budget"/>.</summary>
    /// <exception cref="AudioFormatException">It is malformed.</exception>
    /// <exception cref="AudioLimitException">It would pass the budget.</exception>
    public static Residue Read(ref BitReader reader, int type, IReadOnlyList<Codebook> codebooks, SourceBudget budget)
    {
        var begin = (int)Header.Read(ref reader, 24);
        var end = (int)Header.Read(ref reader, 24);
        var partitionSize = (int)Header.Read(ref reader, 24) + 1;
        var classifications = (int)Header.Read(ref reader, 6) + 1;
        var classbook = (int)Header.Read(ref reader, 8);
        if (begin > end)
        {
            throw new AudioFormatException("A Vorbis residue ends before it begins.");
        }

        if (classbook >= codebooks.Count)
        {
            throw new AudioFormatException("A Vorbis residue names a classbook that doesn't exist.");
        }

        // Each classbook codeword packs Dimensions partition classes, so it must have room for every combination
        // (libvorbis res0.c).
        long combinations = 1;
        for (var d = 0; d < codebooks[classbook].Dimensions; d++)
        {
            combinations *= classifications;
            if (combinations > codebooks[classbook].Entries)
            {
                throw new AudioFormatException("A Vorbis residue's classbook is too small for its classifications.");
            }
        }

        var cascades = budget.Array<int>(classifications);
        var stages = 0;
        for (var c = 0; c < classifications; c++)
        {
            var low = (int)Header.Read(ref reader, 3);
            var high = Header.ReadFlag(ref reader) ? (int)Header.Read(ref reader, 5) : 0;
            cascades[c] = high * 8 + low;
            stages = Math.Max(stages, Codebook.Ilog(cascades[c]));
        }

        var books = budget.References<int[]>(classifications);
        for (var c = 0; c < classifications; c++)
        {
            books[c] = budget.Array<int>(8);
            for (var pass = 0; pass < 8; pass++)
            {
                books[c][pass] = -1;
                if ((cascades[c] & (1 << pass)) == 0)
                {
                    continue;
                }

                var book = (int)Header.Read(ref reader, 8);
                if (book >= codebooks.Count)
                {
                    throw new AudioFormatException("A Vorbis residue names a codebook that doesn't exist.");
                }

                if (!codebooks[book].HasValues)
                {
                    throw new AudioFormatException("A Vorbis residue's stage book has no lookup.");
                }

                books[c][pass] = book;
            }
        }

        budget.Free(cascades);
        budget.TakeObject();
        return new Residue(type, begin, end, partitionSize, classifications, classbook, (int)combinations, stages, books);
    }
}

/// <summary>A mapping of type 0 (Vorbis I §4.2.4): channel coupling and which floor and residue each submap uses.
/// Immutable: its arrays are its own and never handed out but as read-only spans.</summary>
internal sealed class Mapping
{
    private readonly int[] _magnitudes;
    private readonly int[] _angles;
    private readonly int[] _mux;
    private readonly int[] _submapFloors;
    private readonly int[] _submapResidues;

    private Mapping(int[] magnitudes, int[] angles, int[] mux, int[] submapFloors, int[] submapResidues)
    {
        _magnitudes = magnitudes;
        _angles = angles;
        _mux = mux;
        _submapFloors = submapFloors;
        _submapResidues = submapResidues;
    }

    /// <summary>Per coupling step, its magnitude channel.</summary>
    public ReadOnlySpan<int> Magnitudes => _magnitudes;

    /// <summary>Per coupling step, its angle channel.</summary>
    public ReadOnlySpan<int> Angles => _angles;

    /// <summary>Per channel, its submap.</summary>
    public ReadOnlySpan<int> Mux => _mux;

    /// <summary>Per submap, its floor.</summary>
    public ReadOnlySpan<int> SubmapFloors => _submapFloors;

    /// <summary>Per submap, its residue.</summary>
    public ReadOnlySpan<int> SubmapResidues => _submapResidues;

    /// <summary>Reads a mapping from the setup header, making what it holds through <paramref name="budget"/>.</summary>
    /// <exception cref="AudioFormatException">It is malformed.</exception>
    /// <exception cref="AudioLimitException">It would pass the budget.</exception>
    public static Mapping Read(ref BitReader reader, int channels, int floors, int residues, SourceBudget budget)
    {
        if (Header.Read(ref reader, 16) != 0)
        {
            throw new AudioFormatException("A Vorbis mapping isn't of type 0.");
        }

        var submaps = Header.ReadFlag(ref reader) ? (int)Header.Read(ref reader, 4) + 1 : 1;
        var steps = Header.ReadFlag(ref reader) ? (int)Header.Read(ref reader, 8) + 1 : 0;
        var magnitudes = budget.Array<int>(steps);
        var angles = budget.Array<int>(steps);
        var bits = Codebook.Ilog(channels - 1);
        for (var s = 0; s < steps; s++)
        {
            magnitudes[s] = (int)Header.Read(ref reader, bits);
            angles[s] = (int)Header.Read(ref reader, bits);
            if (magnitudes[s] == angles[s] || magnitudes[s] >= channels || angles[s] >= channels)
            {
                throw new AudioFormatException("A Vorbis mapping couples channels it can't.");
            }
        }

        if (Header.Read(ref reader, 2) != 0)
        {
            throw new AudioFormatException("A Vorbis mapping's reserved bits are set.");
        }

        var mux = budget.Array<int>(channels);
        if (submaps > 1)
        {
            for (var c = 0; c < channels; c++)
            {
                mux[c] = (int)Header.Read(ref reader, 4);
                if (mux[c] >= submaps)
                {
                    throw new AudioFormatException("A Vorbis mapping puts a channel in a submap it doesn't have.");
                }
            }
        }

        var submapFloors = budget.Array<int>(submaps);
        var submapResidues = budget.Array<int>(submaps);
        for (var s = 0; s < submaps; s++)
        {
            Header.Read(ref reader, 8);
            submapFloors[s] = (int)Header.Read(ref reader, 8);
            submapResidues[s] = (int)Header.Read(ref reader, 8);
            if (submapFloors[s] >= floors || submapResidues[s] >= residues)
            {
                throw new AudioFormatException("A Vorbis mapping names a floor or residue that doesn't exist.");
            }
        }

        budget.TakeObject();
        return new Mapping(magnitudes, angles, mux, submapFloors, submapResidues);
    }
}

/// <summary>A mode (Vorbis I §4.2.4): a long or short block and its mapping.</summary>
internal readonly record struct Mode(bool Long, int Mapping);
