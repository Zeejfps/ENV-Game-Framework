using ZGF.Audio.Decoding.Mp3;

namespace ZGF.Audio.Tests;

public class Mp3SyntheticTests
{
    public static TheoryData<string> Names => [.. Mp3Synthetic.Names];

    /// <summary>The committed streams are what the builder makes, so their reference decodes are of these streams.
    /// make-fixtures.sh sets ZGF_WRITE_SYNTHETIC to the fixture folder to write them instead.</summary>
    [Theory]
    [MemberData(nameof(Names))]
    public void The_committed_stream_is_the_builders(string name)
    {
        var made = Mp3Synthetic.Make(name);
        var into = Environment.GetEnvironmentVariable("ZGF_WRITE_SYNTHETIC");
        if (!string.IsNullOrEmpty(into))
        {
            File.WriteAllBytes(Path.Combine(into, name + ".mp3"), made);
            return;
        }

        Assert.Equal(made, File.ReadAllBytes(Mp3Reference.FixturePath(name + ".mp3")));
    }

    /// <summary>An illegal intensity position (MPEG-1's 7, MPEG-2's largest of its width, 13818-3 §2.4.3.2) leaves the
    /// band as it is, so a right channel with no values stays silent; a legal one copies the left into it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_illegal_intensity_position_leaves_its_band_alone(bool mpeg1)
    {
        var version = mpeg1 ? MpegVersion.Mpeg1 : MpegVersion.Mpeg2;
        var illegal = Mp3DecoderTests.ReadAll(Mp3DecoderTests.Open(Mp3Synthetic.Positions(version, illegal: true)).Decoder);
        Assert.Contains(illegal.Where((_, i) => i % 2 == 0), s => s != 0f);
        Assert.All(illegal.Where((_, i) => i % 2 == 1), s => Assert.Equal(0f, s));

        var legal = Mp3DecoderTests.ReadAll(Mp3DecoderTests.Open(Mp3Synthetic.Positions(version, illegal: false)).Decoder);
        Assert.Contains(legal.Where((_, i) => i % 2 == 1), s => s != 0f);
    }
}
