using ZGF.Audio.Signal;

namespace ZGF.Audio.Tests;

/// <summary>A WAV's fold from its speaker mask, as it was before the fold was built from speaker lists.</summary>
public class StereoFoldTests
{
    private const float Minus3dB = 0.70710678f;

    [Fact]
    public void A_WAV_mask_names_its_channels_speakers_lowest_bit_first()
    {
        // 5.1: FL FR FC LFE BL BR.
        var fold = StereoFold.ForWav(6, 0x3F);
        Assert.NotNull(fold);
        (float, float)[] weights = [(1f, 0f), (0f, 1f), (Minus3dB, Minus3dB), (0f, 0f), (Minus3dB, 0f), (0f, Minus3dB)];
        Assert.Equal(weights, Enumerable.Range(0, 6).Select(fold.Weights));

        // 6.1 with back centre and sides: FL FR FC LFE BC SL SR.
        var sixOne = StereoFold.ForWav(7, 0x1 | 0x2 | 0x4 | 0x8 | 0x100 | 0x200 | 0x400);
        Assert.NotNull(sixOne);
        Assert.Equal((0.5f, 0.5f), sixOne.Weights(4));
        Assert.Equal((Minus3dB, 0f), sixOne.Weights(5));
    }

    [Fact]
    public void A_WAV_without_a_known_layout_has_no_fold()
    {
        Assert.Same(StereoFold.Mono, StereoFold.ForWav(1, null));
        Assert.Same(StereoFold.Stereo, StereoFold.ForWav(2, 0));
        Assert.Null(StereoFold.ForWav(3, null));
        Assert.Null(StereoFold.ForWav(3, 0x3));          // fewer speakers than channels
        Assert.Null(StereoFold.ForWav(2, 0x1 | 0x800));  // top centre isn't folded
        Assert.Null(StereoFold.ForWav(1, 0x8));          // the LFE alone would be silence
    }

    [Fact]
    public void A_one_channel_WAV_plays_where_its_speaker_is()
    {
        Assert.Same(StereoFold.Mono, StereoFold.ForWav(1, 0x4));

        // A centre named among more speakers than the file has channels is a centre speaker: -3 dB on each side.
        var centre = StereoFold.ForWav(1, 0x4 | 0x8);
        Assert.NotNull(centre);
        Assert.NotSame(StereoFold.Mono, centre);
        Assert.Equal((Minus3dB, Minus3dB), centre.Weights(0));

        var left = StereoFold.ForWav(1, 0x1);
        Assert.NotNull(left);
        Assert.Equal((1f, 0f), left.Weights(0));
    }
}
