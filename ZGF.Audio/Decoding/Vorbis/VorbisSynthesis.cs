namespace ZGF.Audio.Decoding.Vorbis;

/// <summary>What turns a block's spectrum into samples: per block size its inverse MDCT and its window's slope (Vorbis I
/// §4.3.1), and floor 1's dB table (§10.1). Immutable: its tables are its own; shared by every decoder of a source.
/// Made at open, so decoding never initializes a table.</summary>
internal sealed class VorbisSynthesis
{
    private readonly int _longBlock;
    private readonly Imdct _shortImdct;
    private readonly Imdct _longImdct;
    private readonly float[] _shortSlope;
    private readonly float[] _longSlope;
    private readonly float[] _fromDb;

    private VorbisSynthesis(int longBlock, Imdct shortImdct, Imdct longImdct, float[] shortSlope, float[] longSlope,
        float[] fromDb)
    {
        _fromDb = fromDb;
        _longBlock = longBlock;
        _shortImdct = shortImdct;
        _longImdct = longImdct;
        _shortSlope = shortSlope;
        _longSlope = longSlope;
    }

    /// <summary>Builds the tables for the setup's two block sizes, through <paramref name="budget"/>.</summary>
    /// <exception cref="AudioLimitException">Its tables would pass the budget.</exception>
    public static VorbisSynthesis Build(VorbisSetup setup, SourceBudget budget)
    {
        var shortBlock = setup.ShortBlock;
        var longBlock = setup.LongBlock;
        budget.TakeObject();
        var shortImdct = new Imdct(shortBlock, budget);
        Imdct longImdct;
        if (longBlock == shortBlock)
        {
            longImdct = shortImdct;
        }
        else
        {
            budget.TakeObject();
            longImdct = new Imdct(longBlock, budget);
        }

        var shortSlope = Slope(shortBlock / 2, budget);
        var longSlope = longBlock == shortBlock ? shortSlope : Slope(longBlock / 2, budget);
        budget.Take(1, SourceBudget.ArrayOverhead + 256 * sizeof(float));
        var fromDb = Floor1.MakeFromDb();
        budget.TakeObject();
        return new VorbisSynthesis(longBlock, shortImdct, longImdct, shortSlope, longSlope, fromDb);
    }

    /// <summary>Floor 1's dB table: 256 values.</summary>
    public ReadOnlySpan<float> FromDb => _fromDb;

    public Imdct ImdctFor(int blockSize) => blockSize == _longBlock ? _longImdct : _shortImdct;

    /// <summary>The rising slope of a window side <paramref name="length"/> long: a short or a long block's half.</summary>
    public ReadOnlySpan<float> SlopeOf(int length) => length == _longBlock / 2 ? _longSlope : _shortSlope;

    // Vorbis I §4.3.1: sin(π/2 · sin²((i + ½)/n · π/2)).
    private static float[] Slope(int n, SourceBudget budget)
    {
        var slope = budget.Array<float>(n);
        for (var i = 0; i < n; i++)
        {
            var inner = Math.Sin((i + 0.5) / n * Math.PI / 2);
            slope[i] = (float)Math.Sin(Math.PI / 2 * inner * inner);
        }

        return slope;
    }
}
