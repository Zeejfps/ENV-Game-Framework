using ZGF.Audio.Decoding;
using ZGF.Audio.Signal;

namespace ZGF.Audio;

/// <summary>The formats an engine plays.</summary>
public enum AudioFormat
{
    Wav,

    /// <summary>Ogg Vorbis (Vorbis I).</summary>
    Vorbis,

    /// <summary>MPEG-1, 2 or 2.5 Layer III.</summary>
    Mp3,
}

/// <summary>A sound opened and checked, ready to play. Immutable: many voices may play it at once, each with its own
/// decoder over it.</summary>
public sealed class AudioSource
{
    private readonly Func<IAudioDecoder> _newDecoder;

    internal AudioSource(AudioFormat format, int channels, SampleRate rate, long frames, bool truncated, bool gapless,
        StereoFold fold, long decoderBytes, Func<IAudioDecoder> newDecoder)
    {
        Format = format;
        Truncated = truncated;
        Gapless = gapless;
        Channels = channels;
        Rate = rate;
        Frames = frames;
        Fold = fold;
        DecoderBytes = decoderBytes;
        _newDecoder = newDecoder;
    }

    public AudioFormat Format { get; }

    public int Channels { get; }

    public SampleRate Rate { get; }

    /// <summary>How many frames it plays.</summary>
    public long Frames { get; }

    public TimeSpan Duration => Rate.Duration(Frames);

    /// <summary>Whether the file ends before it says it does (a recording stopped, a download cut): what is there
    /// plays, and no more.</summary>
    public bool Truncated { get; }

    /// <summary>Whether its first and last samples are exactly those its maker meant, so a loop of it has no gap. A WAV
    /// is, unless it was cut short; an Ogg Vorbis is where its stream ends as it says (its last page's granule trims
    /// its end), not where a file cut short ends it at a packet; an MP3 is where its LAME tag gives the encoder's delay
    /// and padding and every frame it counts is there, whole.</summary>
    public bool Gapless { get; }

    internal StereoFold Fold { get; }

    /// <summary>The working memory one decoder of it holds.</summary>
    internal long DecoderBytes { get; }

    internal IAudioDecoder NewDecoder() => _newDecoder();
}
