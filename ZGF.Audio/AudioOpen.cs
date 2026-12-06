namespace ZGF.Audio;

/// <summary>A limit a source can be past.</summary>
public enum AudioLimit
{
    CompressedSize,
    Channels,
    SampleRate,
    Duration,
    DecoderMemory,
}

/// <summary>What a source may be, checked as it is opened. Immutable.</summary>
public sealed record AudioOpenLimits
{
    public static readonly AudioOpenLimits Default = new();

    /// <summary>The most bytes a file may have.</summary>
    public long MostBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>The most channels, 1 to 8.</summary>
    public int MostChannels { get; init; } = 8;

    /// <summary>The longest a source may play.</summary>
    public TimeSpan Longest { get; init; } = TimeSpan.FromHours(2);

    /// <summary>The most working memory one voice's decoder may hold.</summary>
    public long MostDecoderBytes { get; init; } = 8L * 1024 * 1024;
}

/// <summary>What opening a source found.</summary>
public abstract record AudioOpen
{
    private AudioOpen()
    {
    }

    public sealed record Opened(AudioSource Source) : AudioOpen;

    /// <summary>Recognised, and not played: <paramref name="Format"/> names what it is.</summary>
    public sealed record Unsupported(string Format) : AudioOpen;

    /// <summary>Not a file of the format it claims to be, or damaged past reading.</summary>
    public sealed record Malformed(string Why) : AudioOpen;

    /// <summary>Well formed, and past one of the opener's limits.</summary>
    public sealed record TooLarge(AudioLimit Limit) : AudioOpen;
}
