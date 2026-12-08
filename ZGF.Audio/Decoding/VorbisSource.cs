using ZGF.Audio.Decoding.Ogg;
using ZGF.Audio.Decoding.Vorbis;
using ZGF.Audio.Signal;

namespace ZGF.Audio.Decoding;

/// <summary>Opens Ogg Vorbis (Vorbis I): the file's Vorbis stream found and its pages checked, its headers read, its
/// timeline laid out, every allocation of the source counted against <see cref="AudioOpenLimits.MostSourceBytes"/>
/// and each decoder's against <see cref="AudioOpenLimits.MostDecoderBytes"/>.</summary>
internal static class VorbisSource
{
    /// <exception cref="AudioFormatException">The file is malformed.</exception>
    /// <exception cref="AudioLimitException">It is past a limit.</exception>
    /// <exception cref="AudioUnsupportedException">It uses something not played.</exception>
    public static AudioSource Open(byte[] bytes, AudioOpenLimits limits, CancellationToken ct)
    {
        var budget = new SourceBudget(limits.MostSourceBytes);
        var stream = OggStream.FindVorbis(bytes, budget, ct);
        var setup = VorbisSetup.Read(bytes, stream, limits, budget, ct);
        var synthesis = VorbisSynthesis.Build(setup, budget);
        var timeline = VorbisTimeline.Read(bytes, stream, setup, limits, budget, ct);
        var decoderBytes = VorbisDecoder.BytesFor(setup, timeline.LargestPacket);
        if (decoderBytes > limits.MostDecoderBytes)
        {
            throw new AudioLimitException(AudioLimit.DecoderMemory, "A Vorbis decoder would need more memory than allowed.");
        }

        return new AudioSource(AudioFormat.Vorbis, setup.Channels, setup.Rate, timeline.Frames, truncated: !stream.Ended,
            gapless: timeline.Gapless, StereoFold.ForVorbis(setup.Channels), decoderBytes,
            () => new VorbisDecoder(bytes, stream, setup, synthesis, timeline));
    }
}
