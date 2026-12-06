namespace ZGF.Audio;

/// <summary>A linear gain, from 0 (silent) to 4; 1 leaves a signal as it is.</summary>
public readonly record struct Gain
{
    public const float Most = 4f;

    public static readonly Gain Silent = new(0f);
    public static readonly Gain Unity = new(1f);

    private Gain(float value)
    {
        Value = value;
    }

    public float Value { get; }

    /// <summary>The gain <paramref name="value"/>, clamped to 0 to <see cref="Most"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">It is NaN or infinite.</exception>
    public static Gain Of(float value)
    {
        if (!float.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "A gain must be finite.");
        }

        return new Gain(Math.Clamp(value, 0f, Most));
    }

    public override string ToString() => Value.ToString("0.###");
}

/// <summary>Where a voice sits between the left (−1) and the right (1); at 0 both sides play as they are.</summary>
public readonly record struct Pan
{
    public static readonly Pan Centre = new(0f);

    private Pan(float value)
    {
        Value = value;
    }

    public float Value { get; }

    /// <summary>The pan <paramref name="value"/>, clamped to −1 to 1.</summary>
    /// <exception cref="ArgumentOutOfRangeException">It is NaN or infinite.</exception>
    public static Pan Of(float value)
    {
        if (!float.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "A pan must be finite.");
        }

        return new Pan(Math.Clamp(value, -1f, 1f));
    }

    public override string ToString() => Value.ToString("0.###");
}

/// <summary>Frames a second, 8 kHz to 192 kHz.</summary>
public readonly record struct SampleRate
{
    public const int Lowest = 8_000;
    public const int Highest = 192_000;

    private SampleRate(int hertz)
    {
        Hertz = hertz;
    }

    public int Hertz { get; }

    public static bool TryOf(long hertz, out SampleRate rate)
    {
        if (hertz < Lowest || hertz > Highest)
        {
            rate = default;
            return false;
        }

        rate = new SampleRate((int)hertz);
        return true;
    }

    /// <exception cref="ArgumentOutOfRangeException">It is outside 8 kHz to 192 kHz.</exception>
    public static SampleRate Of(int hertz)
    {
        if (!TryOf(hertz, out var rate))
        {
            throw new ArgumentOutOfRangeException(nameof(hertz), hertz, $"A sample rate is {Lowest} to {Highest} Hz.");
        }

        return rate;
    }

    /// <summary>The time <paramref name="frames"/> frames last at this rate.</summary>
    public TimeSpan Duration(long frames) => TimeSpan.FromTicks((long)((Int128)frames * TimeSpan.TicksPerSecond / Hertz));

    /// <summary>The frame <paramref name="time"/> falls on at this rate, rounded down; negative times are frame 0.</summary>
    public long FrameAt(TimeSpan time)
    {
        if (time <= TimeSpan.Zero)
        {
            return 0;
        }

        return (long)((Int128)time.Ticks * Hertz / TimeSpan.TicksPerSecond);
    }

    public override string ToString() => $"{Hertz} Hz";
}
