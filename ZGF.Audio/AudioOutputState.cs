namespace ZGF.Audio;

/// <summary>How the engine's output stands, as of its last <see cref="AudioEngine.Update"/>.</summary>
public abstract record AudioOutputState
{
    private AudioOutputState()
    {
    }

    /// <summary>No device is held: nothing has played yet, or nothing has for a while.</summary>
    public sealed record Idle : AudioOutputState;

    /// <summary>A device is being opened.</summary>
    public sealed record Opening : AudioOutputState;

    /// <summary>Playing to <paramref name="Device"/> at <paramref name="Rate"/>, heard <paramref name="Latency"/> after it
    /// is mixed.</summary>
    public sealed record Running(string Device, SampleRate Rate, TimeSpan Latency) : AudioOutputState;

    /// <summary>The device went away; another is being looked for, voices holding where they were heard.</summary>
    public sealed record Lost : AudioOutputState;

    /// <summary>No device could be opened; tried again later.</summary>
    public sealed record NoDevice(string Why) : AudioOutputState;

    /// <summary>The engine can't play any more.</summary>
    public sealed record Failed(string Why) : AudioOutputState;
}
