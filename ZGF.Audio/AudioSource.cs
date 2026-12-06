using ZGF.Audio.Decoding;
using ZGF.Audio.Signal;

namespace ZGF.Audio;

/// <summary>The formats an engine plays.</summary>
public enum AudioFormat
{
    Wav,
}

/// <summary>A sound opened and checked, ready to play. Immutable: many voices may play it at once, each with its own
/// decoder over it.</summary>
public sealed class AudioSource
{
    private readonly Func<IAudioDecoder> _newDecoder;

    internal AudioSource(AudioFormat format, int channels, SampleRate rate, long frames, StereoFold fold,
        long decoderBytes, Func<IAudioDecoder> newDecoder)
    {
        Format = format;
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

    /// <summary>Whether its first and last samples are exactly those its maker meant, so a loop of it has no gap. A WAV
    /// always is.</summary>
    public bool Gapless => Format == AudioFormat.Wav;

    internal StereoFold Fold { get; }

    /// <summary>The working memory one decoder of it holds.</summary>
    internal long DecoderBytes { get; }

    internal IAudioDecoder NewDecoder() => _newDecoder();
}
