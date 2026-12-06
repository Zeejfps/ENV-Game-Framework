namespace ZGF.Audio;

/// <summary>Which output an engine plays to.</summary>
public enum OutputChoice
{
    /// <summary>The system's default device.</summary>
    System,

    /// <summary>None: voices play silently on a clock (tests, headless).</summary>
    None,
}

/// <summary>What voices do while no device can be opened.</summary>
public enum WhenSilent
{
    /// <summary>Hold where they were heard, and go on when a device comes.</summary>
    Hold,

    /// <summary>Go on silently on a clock, as if heard.</summary>
    RunOn,
}

/// <summary>How an engine is set up.</summary>
public sealed record AudioEngineOptions
{
    public const int MostVoices = 64;

    /// <summary>How many voices may play at once, 1 to <see cref="MostVoices"/>.</summary>
    public int Voices { get; init; } = 16;

    /// <summary>The memory voices may hold together: their buffers, decoders and resampling tables.</summary>
    public long BudgetBytes { get; init; } = 48L * 1024 * 1024;

    public OutputChoice Output { get; init; } = OutputChoice.System;

    public WhenSilent WhenSilent { get; init; } = WhenSilent.Hold;

    /// <summary>How long the device is kept with nothing playing before it is let go.</summary>
    public TimeSpan IdleRelease { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>What a source may be, checked as it is opened.</summary>
    public AudioOpenLimits OpenLimits { get; init; } = AudioOpenLimits.Default;

    /// <summary>Wall time, for letting the device go and trying it again.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    internal void Validate()
    {
        if (Voices < 1 || Voices > MostVoices)
        {
            throw new ArgumentOutOfRangeException(nameof(Voices), Voices, $"An engine has 1 to {MostVoices} voices.");
        }

        if (BudgetBytes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(BudgetBytes), BudgetBytes, "The budget must be positive.");
        }

        OpenLimits.Validate();
        if (IdleRelease < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(IdleRelease), IdleRelease, "The idle time can't be negative.");
        }
    }
}
