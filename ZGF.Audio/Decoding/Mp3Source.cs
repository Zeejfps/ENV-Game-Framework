using ZGF.Audio.Decoding.Mp3;
using ZGF.Audio.Signal;

namespace ZGF.Audio.Decoding;

/// <summary>Opens MP3 (MPEG-1, 2 and 2.5 Layer III): its frames indexed and its timeline laid out, the index counted
/// against <see cref="AudioOpenLimits.MostSourceBytes"/> and each decoder against
/// <see cref="AudioOpenLimits.MostDecoderBytes"/>.</summary>
internal static class Mp3Source
{
    /// <exception cref="AudioFormatException">The file is malformed.</exception>
    /// <exception cref="AudioLimitException">It is past a limit.</exception>
    /// <exception cref="AudioUnsupportedException">It is MPEG audio this doesn't play.</exception>
    public static AudioSource Open(byte[] bytes, AudioOpenLimits limits, CancellationToken ct)
    {
        var budget = new SourceBudget(limits.MostSourceBytes);
        var stream = Mp3Stream.Read(bytes, limits, budget, ct);
        var channels = stream.First.Channels;
        var decoderBytes = Mp3Decoder.BytesFor(channels, stream.SamplesPerFrame);
        if (decoderBytes > limits.MostDecoderBytes)
        {
            throw new AudioLimitException(AudioLimit.DecoderMemory, "An MP3 decoder would need more memory than allowed.");
        }

        return new AudioSource(AudioFormat.Mp3, channels, SampleRate.Of(stream.First.Hertz), stream.Frames, stream.Truncated,
            stream.Gapless, channels == 1 ? StereoFold.Mono : StereoFold.Stereo, decoderBytes,
            () => new Mp3Decoder(bytes, stream));
    }
}
