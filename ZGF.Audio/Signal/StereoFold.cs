using System.Numerics;

namespace ZGF.Audio.Signal;

/// <summary>Folds a source's channels to stereo: mono to both sides, stereo as it is, and the usual surround layouts (3.0,
/// quad, 5.0, 5.1, 6.1, 7.1) by ITU-R BS.775's coefficients, the LFE dropped.</summary>
internal sealed class StereoFold
{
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
    private const uint Known = FrontLeft | FrontRight | FrontCentre | LowFrequency | BackLeft | BackRight | BackCentre | SideLeft | SideRight;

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
        var left = new float[channels];
        var right = new float[channels];
        for (var channel = 0; channel < channels; channel++)
        {
            var speaker = bits & (uint)-(int)bits;
            bits &= bits - 1;
            if ((speaker & Known) == 0)
            {
                return null;
            }

            (left[channel], right[channel]) = speaker switch
            {
                FrontLeft => (1f, 0f),
                FrontRight => (0f, 1f),
                FrontCentre => (Minus3dB, Minus3dB),
                LowFrequency => (0f, 0f),
                BackLeft or SideLeft => (Minus3dB, 0f),
                BackRight or SideRight => (0f, Minus3dB),
                BackCentre => (0.5f, 0.5f),
                _ => throw new ArgumentOutOfRangeException(nameof(mask), speaker, null),
            };
        }

        if (channels == 1 && left[0] == 0f && right[0] == 0f)
        {
            return null;
        }

        return channels == 1 && mask == FrontCentre ? Mono : new StereoFold(channels, left, right);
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
