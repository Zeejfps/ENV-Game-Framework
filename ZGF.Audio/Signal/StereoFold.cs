using System.Numerics;

namespace ZGF.Audio.Signal;

/// <summary>Folds a source's channels to stereo: mono to both sides, stereo as it is, and the usual surround layouts (3.0,
/// quad, 5.0, 5.1, 6.1, 7.1) by ITU-R BS.775's coefficients, the LFE dropped. Built from each channel's speaker, which a
/// WAV names by its mask and Vorbis by its channel count.</summary>
internal sealed class StereoFold
{
    /// <summary>The speakers a channel may be for.</summary>
    public enum Speaker
    {
        FrontLeft,
        FrontRight,
        FrontCentre,
        LowFrequency,
        BackLeft,
        BackRight,
        BackCentre,
        SideLeft,
        SideRight,
    }

    private const float Minus3dB = 0.70710678f;

    // WAVE_FORMAT_EXTENSIBLE's speaker bits, in channel order.
    private const uint FrontLeft = 0x1;
    private const uint FrontRight = 0x2;
    private const uint FrontCentre = 0x4;
    private const uint LowFrequency = 0x8;
    private const uint BackLeft = 0x10;
    private const uint BackRight = 0x20;
    private const uint BackCentre = 0x100;
    private const uint SideLeft = 0x200;
    private const uint SideRight = 0x400;

    public static readonly StereoFold Mono = new(1, [1f], [1f]);
    public static readonly StereoFold Stereo = new(2, [1f, 0f], [0f, 1f]);

    private readonly float[] _left;
    private readonly float[] _right;

    private StereoFold(int channels, float[] left, float[] right)
    {
        Channels = channels;
        _left = left;
        _right = right;
    }

    public int Channels { get; }

    /// <summary>The fold for a WAV of <paramref name="channels"/>, by its speaker mask where it has one; null where its
    /// layout isn't known (more than two channels without a mask, or speakers not folded).</summary>
    public static StereoFold? ForWav(int channels, uint? mask)
    {
        if (mask == null || mask == 0)
        {
            return channels switch
            {
                1 => Mono,
                2 => Stereo,
                _ => null,
            };
        }

        var bits = mask.Value;
        if (BitOperations.PopCount(bits) < channels)
        {
            return null;
        }

        // The lowest set bits name the channels in order; any beyond the channels are ignored.
        var speakers = new Speaker[channels];
        for (var channel = 0; channel < channels; channel++)
        {
            var bit = bits & (uint)-(int)bits;
            bits &= bits - 1;
            Speaker? speaker = bit switch
            {
                FrontLeft => Speaker.FrontLeft,
                FrontRight => Speaker.FrontRight,
                FrontCentre => Speaker.FrontCentre,
                LowFrequency => Speaker.LowFrequency,
                BackLeft => Speaker.BackLeft,
                BackRight => Speaker.BackRight,
                BackCentre => Speaker.BackCentre,
                SideLeft => Speaker.SideLeft,
                SideRight => Speaker.SideRight,
                _ => null,
            };
            if (speaker == null)
            {
                return null;
            }

            speakers[channel] = speaker.Value;
        }

        // One channel for the LFE alone would be silence.
        if (channels == 1 && speakers[0] == Speaker.LowFrequency)
        {
            return null;
        }

        // Only a mask of the centre alone plays at full level on both sides; with other bits beyond the channel it is a
        // centre speaker, at -3 dB each side, as any other.
        return channels == 1 && mask == FrontCentre ? Mono : Of(speakers);
    }

    /// <summary>The fold for a Vorbis stream of <paramref name="channels"/>, 1 to 8, in Vorbis I §4.3.9's order.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Not 1 to 8 channels: Vorbis names no order for more.</exception>
    public static StereoFold ForVorbis(int channels) => channels switch
    {
        1 => Mono,
        2 => Stereo,
        3 => Of([Speaker.FrontLeft, Speaker.FrontCentre, Speaker.FrontRight]),
        4 => Of([Speaker.FrontLeft, Speaker.FrontRight, Speaker.BackLeft, Speaker.BackRight]),
        5 => Of([Speaker.FrontLeft, Speaker.FrontCentre, Speaker.FrontRight, Speaker.BackLeft, Speaker.BackRight]),
        6 => Of([Speaker.FrontLeft, Speaker.FrontCentre, Speaker.FrontRight, Speaker.BackLeft, Speaker.BackRight, Speaker.LowFrequency]),
        7 => Of([Speaker.FrontLeft, Speaker.FrontCentre, Speaker.FrontRight, Speaker.SideLeft, Speaker.SideRight, Speaker.BackCentre,
            Speaker.LowFrequency]),
        8 => Of([Speaker.FrontLeft, Speaker.FrontCentre, Speaker.FrontRight, Speaker.SideLeft, Speaker.SideRight, Speaker.BackLeft,
            Speaker.BackRight, Speaker.LowFrequency]),
        _ => throw new ArgumentOutOfRangeException(nameof(channels), channels, "Vorbis orders 1 to 8 channels."),
    };

    /// <summary>The weights of each speaker into the left and the right.</summary>
    public static (float Left, float Right) WeightsOf(Speaker speaker) => speaker switch
    {
        Speaker.FrontLeft => (1f, 0f),
        Speaker.FrontRight => (0f, 1f),
        Speaker.FrontCentre => (Minus3dB, Minus3dB),
        Speaker.LowFrequency => (0f, 0f),
        Speaker.BackLeft or Speaker.SideLeft => (Minus3dB, 0f),
        Speaker.BackRight or Speaker.SideRight => (0f, Minus3dB),
        Speaker.BackCentre => (0.5f, 0.5f),
        _ => throw new ArgumentOutOfRangeException(nameof(speaker), speaker, null),
    };

    /// <summary>The weight of channel <paramref name="channel"/> into the left and the right.</summary>
    public (float Left, float Right) Weights(int channel) => (_left[channel], _right[channel]);

    private static StereoFold Of(ReadOnlySpan<Speaker> speakers)
    {
        var left = new float[speakers.Length];
        var right = new float[speakers.Length];
        for (var channel = 0; channel < speakers.Length; channel++)
        {
            (left[channel], right[channel]) = WeightsOf(speakers[channel]);
        }

        return new StereoFold(speakers.Length, left, right);
    }

    /// <summary>Folds <paramref name="frames"/> interleaved frames of <see cref="Channels"/> into stereo.</summary>
    public void Fold(ReadOnlySpan<float> source, int frames, Span<float> stereo)
    {
        if (ReferenceEquals(this, Stereo))
        {
            source[..(frames * 2)].CopyTo(stereo);
            return;
        }

        if (ReferenceEquals(this, Mono))
        {
            for (var i = 0; i < frames; i++)
            {
                stereo[i * 2] = source[i];
                stereo[i * 2 + 1] = source[i];
            }

            return;
        }

        for (var i = 0; i < frames; i++)
        {
            var frame = source.Slice(i * Channels, Channels);
            var l = 0f;
            var r = 0f;
            for (var c = 0; c < Channels; c++)
            {
                l += frame[c] * _left[c];
                r += frame[c] * _right[c];
            }

            stereo[i * 2] = l;
            stereo[i * 2 + 1] = r;
        }
    }
}
