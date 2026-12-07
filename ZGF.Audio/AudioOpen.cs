namespace ZGF.Audio;

/// <summary>A limit a source can be past.</summary>
public enum AudioLimit
{
    CompressedSize,
    Channels,
    SampleRate,
    Duration,
    DecoderMemory,

    /// <summary>The memory a source holds once for all its voices (a Vorbis setup's codebooks and tables, its seek
    /// points), or needs at once while opening.</summary>
    SourceMemory,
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

    /// <summary>The most memory one source may hold for all its voices, and need at once while it opens: a Vorbis
    /// setup's codebooks and tables and its seek points. Not counted per voice.</summary>
    public long MostSourceBytes { get; init; } = 16L * 1024 * 1024;

    /// <summary>The most channels any source may have, whatever the limits say: the engine folds 1 to 8.</summary>
    internal const int ChannelCeiling = 8;

    /// <exception cref="ArgumentOutOfRangeException">A limit is outside what the engine can play.</exception>
    internal void Validate()
    {
        if (MostBytes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MostBytes), MostBytes, "The size limit must be positive.");
        }

        if (MostChannels < 1 || MostChannels > ChannelCeiling)
        {
            throw new ArgumentOutOfRangeException(nameof(MostChannels), MostChannels, $"Sources have 1 to {ChannelCeiling} channels.");
        }

        if (Longest <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(Longest), Longest, "The length limit must be positive.");
        }

        if (MostDecoderBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MostDecoderBytes), MostDecoderBytes, "The decoder limit can't be negative.");
        }

        if (MostSourceBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MostSourceBytes), MostSourceBytes, "The source limit can't be negative.");
        }
    }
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
