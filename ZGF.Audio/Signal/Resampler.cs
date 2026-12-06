namespace ZGF.Audio.Signal;

/// <summary>A polyphase windowed-sinc filter from one rate to another: <see cref="Phases"/> phases a source frame apart,
/// each <see cref="Taps"/> long (<see cref="Half"/> a side), linearly interpolated between. The cutoff is 0.45 of the
/// lower of the two rates; the window is Kaiser's, β 9; the half-length is 32 source frames, scaled by from/to when
/// downsampling. Built once per pair of rates, off the output thread.</summary>
internal sealed class ResampleTable
{
    public const int Phases = 512;
    private const double Beta = 9.0;
    private const double CutoffShare = 0.45;
    private const int BaseHalf = 32;

    private ResampleTable(int from, int to, int half, float[] coefficients)
    {
        From = from;
        To = to;
        Half = half;
        Coefficients = coefficients;
    }

    public int From { get; }

    public int To { get; }

    /// <summary>Taps a side: an output at source time t reads frames floor(t) − Half + 1 to floor(t) + Half.</summary>
    public int Half { get; }

    public int Taps => Half * 2;

    /// <summary>Row p (0 to <see cref="Phases"/>) holds the taps for a fraction p/Phases past a frame.</summary>
    public float[] Coefficients { get; }

    public long Bytes => (long)Coefficients.Length * sizeof(float);

    /// <summary>The bytes a table from <paramref name="from"/> to <paramref name="to"/> Hz holds; 0 where the rates are
    /// the same and no table is needed.</summary>
    public static long BytesFor(int from, int to)
    {
        return from == to ? 0 : (long)(Phases + 1) * 2 * HalfFor(from, to) * sizeof(float);
    }

    /// <summary>The most a table from <paramref name="from"/> Hz can hold, whatever the output's rate: the most
    /// downsampling (to the lowest rate) makes the longest filter, and upsampling's is the same at any rate.</summary>
    public static long WorstBytesFrom(int from)
    {
        return from > SampleRate.Lowest ? BytesFor(from, SampleRate.Lowest) : BytesFor(from, SampleRate.Highest);
    }

    public static ResampleTable Build(int from, int to)
    {
        var half = HalfFor(from, to);
        var taps = half * 2;
        // The cutoff in cycles per source frame.
        var cutoff = CutoffShare * Math.Min(from, to) / from;
        var coefficients = new float[(Phases + 1) * taps];
        var row = new double[taps];
        var besselBeta = BesselI0(Beta);
        for (var p = 0; p <= Phases; p++)
        {
            var fraction = (double)p / Phases;
            var sum = 0.0;
            for (var k = 0; k < taps; k++)
            {
                // Tap k reads frame floor(t) − half + 1 + k, which lies x frames from t.
                var x = (k - half + 1) - fraction;
                var value = 2 * cutoff * Sinc(2 * cutoff * x) * Kaiser(x / half, besselBeta);
                row[k] = value;
                sum += value;
            }

            // Each phase sums to exactly 1, so a constant passes unchanged.
            for (var k = 0; k < taps; k++)
            {
                coefficients[p * taps + k] = (float)(row[k] / sum);
            }
        }

        return new ResampleTable(from, to, half, coefficients);
    }

    private static int HalfFor(int from, int to)
    {
        return from <= to ? BaseHalf : (int)Math.Ceiling(BaseHalf * (double)from / to);
    }

    private static double Sinc(double x)
    {
        return Math.Abs(x) < 1e-12 ? 1.0 : Math.Sin(Math.PI * x) / (Math.PI * x);
    }

    private static double Kaiser(double u, double besselBeta)
    {
        var inside = 1 - u * u;
        return inside <= 0 ? 0 : BesselI0(Beta * Math.Sqrt(inside)) / besselBeta;
    }

    private static double BesselI0(double x)
    {
        var sum = 1.0;
        var term = 1.0;
        var half = x / 2;
        for (var k = 1; k < 64; k++)
        {
            term *= half / k;
            var square = term * term;
            sum += square;
            if (square < sum * 1e-17)
            {
                break;
            }
        }

        return sum;
    }
}

/// <summary>Turns stereo frames at one rate into stereo frames at another, exactly where they fall: the output's frames
/// are at source times <c>t, t + step, t + 2·step …</c>, held as whole ticks of <c>1/Den</c> of a source frame (from/to
/// reduced), so nothing drifts however long it runs. Source frames are fed in order; an output is made once every frame
/// its taps read has been fed. Where the rates are the same it copies, untouched.</summary>
internal sealed class Resampler
{
    private const int Spare = 2048;

    private readonly ResampleTable? _table;
    private readonly int _before;
    private readonly int _after;
    private readonly float[] _frames;
    private long _base;
    private int _count;

    /// <summary>The bytes a resampler from <paramref name="from"/> to <paramref name="to"/> Hz holds of its own (its
    /// table aside).</summary>
    public static long BytesFor(int from, int to)
    {
        var taps = from == to ? 0 : ResampleTable.BytesFor(from, to) / ((ResampleTable.Phases + 1) * sizeof(float));
        return (taps + 1 + Spare) * 2L * sizeof(float);
    }

    /// <summary>The most a resampler from <paramref name="from"/> Hz can hold of its own, whatever the output's
    /// rate.</summary>
    public static long WorstBytesFrom(int from)
    {
        return from > SampleRate.Lowest ? BytesFor(from, SampleRate.Lowest) : BytesFor(from, SampleRate.Highest);
    }

    /// <param name="table">The filter, or null where the rates are the same.</param>
    public Resampler(int from, int to, ResampleTable? table)
    {
        var gcd = Gcd(from, to);
        Step = from / gcd;
        Den = to / gcd;
        _table = from == to ? null : table ?? throw new ArgumentNullException(nameof(table));
        _before = _table == null ? 0 : _table.Half - 1;
        _after = _table == null ? 0 : _table.Half;
        _frames = new float[(_before + _after + 1 + Spare) * 2];
    }

    /// <summary>Ticks a source frame is divided into.</summary>
    public long Den { get; }

    /// <summary>Ticks each output frame moves on.</summary>
    public long Step { get; }

    /// <summary>The source time of the next output, in ticks.</summary>
    public long Time { get; private set; }

    /// <summary>The next source frame to feed.</summary>
    public long NextFeed => _base + _count;

    /// <summary>How many more source frames may be fed now.</summary>
    public int Room => _frames.Length / 2 - _count;

    /// <summary>Starts again at source time <paramref name="ticks"/>, with nothing fed: the next frame to feed is the first
    /// the filter reads for that time, which may be before 0.</summary>
    public void Restart(long ticks)
    {
        Time = ticks;
        _base = FloorFrame(ticks) - _before;
        _count = 0;
    }

    /// <summary>Feeds <paramref name="frames"/> stereo frames from <see cref="NextFeed"/> on.</summary>
    public void Feed(ReadOnlySpan<float> stereo, int frames)
    {
        Compact();
        if (frames > Room)
        {
            throw new InvalidOperationException("Fed more than there is room for.");
        }

        stereo[..(frames * 2)].CopyTo(_frames.AsSpan(_count * 2));
        _count += frames;
    }

    /// <summary>Makes up to <c>into.Length / 2</c> stereo frames while what they read has been fed and the source time is
    /// before <paramref name="endTicks"/>; how many it made.</summary>
    public int Produce(Span<float> into, long endTicks)
    {
        var made = 0;
        var most = into.Length / 2;
        while (made < most && Time < endTicks)
        {
            var frame = FloorFrame(Time);
            if (frame + _after >= _base + _count)
            {
                break;
            }

            var at = (int)(frame - _base);
            if (_table == null)
            {
                into[made * 2] = _frames[at * 2];
                into[made * 2 + 1] = _frames[at * 2 + 1];
            }
            else
            {
                Filter(at - _before, Time - frame * Den, out into[made * 2], out into[made * 2 + 1]);
            }

            Time += Step;
            made++;
        }

        return made;
    }

    private void Filter(int first, long fractionTicks, out float left, out float right)
    {
        var table = _table!;
        var taps = table.Taps;
        var phase = (double)fractionTicks * ResampleTable.Phases / Den;
        var p = (int)phase;
        var blend = (float)(phase - p);
        var coefficients = table.Coefficients.AsSpan(p * taps, taps * 2);
        var frames = _frames.AsSpan(first * 2, taps * 2);
        var l = 0f;
        var r = 0f;
        for (var k = 0; k < taps; k++)
        {
            var c = coefficients[k] + blend * (coefficients[taps + k] - coefficients[k]);
            l += frames[k * 2] * c;
            r += frames[k * 2 + 1] * c;
        }

        left = l;
        right = r;
    }

    /// <summary>Drops the frames no later output reads, making room to feed.</summary>
    public void Compact()
    {
        var keepFrom = FloorFrame(Time) - _before;
        var drop = (int)Math.Clamp(keepFrom - _base, 0, _count);
        if (drop == 0)
        {
            return;
        }

        _frames.AsSpan(drop * 2, (_count - drop) * 2).CopyTo(_frames);
        _count -= drop;
        _base += drop;
    }

    private long FloorFrame(long ticks)
    {
        return ticks >= 0 ? ticks / Den : (ticks - Den + 1) / Den;
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }

        return a;
    }
}
