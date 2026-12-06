namespace ZGF.Audio;

/// <summary>A handle to one sound playing on one engine. It goes on naming that sound only: once its slot is reused, or
/// on another engine, it reads <see cref="VoiceState.Gone"/> and commands to it do nothing.</summary>
public readonly record struct Voice(int Engine, int Slot, int Generation);

/// <summary>How a voice is to start.</summary>
public sealed record PlayOptions
{
    public static readonly PlayOptions Default = new();

    public Gain Gain { get; init; } = Gain.Unity;

    public Pan Pan { get; init; } = Pan.Centre;

    /// <summary>Whether it plays again from the start each time it ends, without a gap.</summary>
    public bool Loop { get; init; }

    /// <summary>Where in the source it starts.</summary>
    public TimeSpan StartAt { get; init; } = TimeSpan.Zero;
}

/// <summary>What <see cref="AudioEngine.Play"/> did.</summary>
public abstract record PlayResult
{
    private PlayResult()
    {
    }

    public sealed record Started(Voice Voice) : PlayResult;

    /// <summary>Every voice the engine has is playing or not yet free.</summary>
    public sealed record NoVoiceFree : PlayResult;

    /// <summary>Playing it would hold more memory than the engine's budget.</summary>
    public sealed record OverBudget(long Needed, long Left) : PlayResult;
}

/// <summary>What a voice is doing, as of the engine's last <see cref="AudioEngine.Update"/>.</summary>
public abstract record VoiceState
{
    private VoiceState()
    {
    }

    /// <summary>Asked to play; nothing of it heard yet.</summary>
    public sealed record Starting : VoiceState;

    /// <summary>Heard now at <paramref name="Heard"/> into the source.</summary>
    public sealed record Playing(TimeSpan Heard) : VoiceState;

    /// <summary>Paused, to go on from <paramref name="At"/>.</summary>
    public sealed record Paused(TimeSpan At) : VoiceState;

    /// <summary>Playing, and going to <paramref name="To"/>, which isn't heard yet.</summary>
    public sealed record Seeking(TimeSpan To) : VoiceState;

    /// <summary>Played to its end, or stopped.</summary>
    public sealed record Ended : VoiceState;

    /// <summary>It couldn't go on.</summary>
    public sealed record Failed(string Why) : VoiceState;

    /// <summary>The handle no longer names a voice of this engine.</summary>
    public sealed record Gone : VoiceState;
}
