namespace ZGF.Audio.Decoding;

/// <summary>A file isn't what it claims to be, or is damaged past reading.</summary>
internal sealed class AudioFormatException(string message) : FormatException(message);

/// <summary>A file is well formed and past a limit.</summary>
internal sealed class AudioLimitException(AudioLimit limit, string message) : Exception(message)
{
    public AudioLimit Limit { get; } = limit;
}

/// <summary>A file is well formed and uses something not played, named by <see cref="Format"/>.</summary>
internal sealed class AudioUnsupportedException(string format) : Exception($"{format} isn't supported.")
{
    public string Format { get; } = format;
}
