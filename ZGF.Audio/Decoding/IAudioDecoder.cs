namespace ZGF.Audio.Decoding;

/// <summary>One voice's way through a source: frames of its channels, interleaved, as floats in −1 to 1. Used by one
/// thread at a time (the decode worker).</summary>
internal interface IAudioDecoder
{
    int Channels { get; }

    long Frames { get; }

    /// <summary>The frame the next <see cref="Read"/> starts at.</summary>
    long Position { get; }

    /// <summary>Reads up to <c>into.Length / Channels</c> frames from <see cref="Position"/>; how many it read, 0 only
    /// at the end.</summary>
    /// <exception cref="AudioFormatException">The source is damaged here.</exception>
    int Read(Span<float> into);

    /// <summary>Moves to <paramref name="frame"/>, clamped to the source.</summary>
    void Seek(long frame);
}
