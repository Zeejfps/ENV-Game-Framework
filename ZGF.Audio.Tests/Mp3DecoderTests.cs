using System.Text.Json;
using ZGF.Audio.Decoding;
using ZGF.Audio.Decoding.Mp3;

namespace ZGF.Audio.Tests;

/// <summary>A fixture's reference decode, from mpg123 (make-fixtures.sh): gapless where the file has a LAME tag,
/// else every sample its frames decode to.</summary>
internal sealed record Mp3Reference(int Channels, int Rate, long Frames, float[] Samples)
{
    public static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Mp3", name);

    public static byte[] File(string name) => System.IO.File.ReadAllBytes(FixturePath(name + ".mp3"));

    public static Mp3Reference Of(string name)
    {
        using var json = JsonDocument.Parse(System.IO.File.ReadAllText(FixturePath(name + ".json")));
        var root = json.RootElement;
        var bytes = System.IO.File.ReadAllBytes(FixturePath(name + ".f32"));
        var samples = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, samples, 0, bytes.Length);
        return new Mp3Reference(root.GetProperty("channels").GetInt32(), root.GetProperty("rate").GetInt32(),
            root.GetProperty("frames").GetInt64(), samples);
    }
}

public class Mp3DecoderTests
{
    public static TheoryData<string> Fixtures =>
    [
        "sine-stereo-44k", "sweep-stereo-48k-v2", "max-stereo-32k", "lr-stereo-44k", "ms-stereo-44k", "vbr-stereo-44k-v0",
        "clicks-stereo-44k", "clicks-mono-24k", "noise-mono-22k", "tone-mono-11k", "low-stereo-8k", "long-mono-8k",
        "crc-stereo-44k", "nores-stereo-44k", "untagged-stereo-44k", "loud-stereo-44k", "silence-stereo-44k",
        "short-mono-44k", .. Mp3Synthetic.Names,
    ];

    internal static (Mp3Decoder Decoder, Mp3Stream Stream) Open(byte[] file)
    {
        var limits = AudioOpenLimits.Default;
        var stream = Mp3Stream.Read(file, limits, new SourceBudget(limits.MostSourceBytes), CancellationToken.None);
        return (new Mp3Decoder(file, stream), stream);
    }

    internal static (Mp3Decoder Decoder, Mp3Stream Stream) OpenFixture(string name) => Open(Mp3Reference.File(name));

    /// <summary>Reads to the end in reads of <paramref name="frames"/> frames, checking the count and that the end
    /// stays the end; unclamped unless <paramref name="clamped"/>.</summary>
    internal static float[] ReadAll(Mp3Decoder decoder, int frames = 1000, bool clamped = false)
    {
        int Read(Span<float> into) => clamped ? decoder.Read(into) : decoder.ReadUnclamped(into);
        var all = new float[(decoder.Frames - decoder.Position) * decoder.Channels];
        var at = 0;
        while (true)
        {
            var span = all.AsSpan(at * decoder.Channels, (int)Math.Min(frames, decoder.Frames - decoder.Position) * decoder.Channels);
            var read = Read(span.Length == 0 ? new float[frames * decoder.Channels] : span);
            if (read == 0)
            {
                break;
            }

            at += read;
        }

        Assert.Equal(all.Length / decoder.Channels, at);
        Assert.Equal(decoder.Frames, decoder.Position);
        Assert.Equal(0, Read(new float[64 * decoder.Channels]));
        Assert.Equal(0, Read(new float[64 * decoder.Channels]));
        return all;
    }

    /// <summary>What mpg123 gives for the samples the source plays: where the file has no LAME tag mpg123 trims nothing,
    /// and the source trims the decoder's delay.</summary>
    internal static float[] Expected(string name, Mp3Stream stream)
    {
        var reference = Mp3Reference.Of(name);
        var from = stream.Gapless ? 0 : Mp3Stream.DecoderDelay * reference.Channels;
        return reference.Samples[from..];
    }

    /// <summary>Within ISO/IEC 11172-4's full-accuracy bounds of the reference, as a difference between two decoders:
    /// RMS under 2^-15/√12 and peak under 2^-14, of full scale or of the reference's peak where that passes it (float
    /// error grows with the values summed).</summary>
    internal static void AssertWithinIsoBounds(float[] expected, float[] actual, string what)
    {
        Assert.Equal(expected.Length, actual.Length);
        var scale = Math.Max(1.0, expected.Length == 0 ? 0 : expected.Max(Math.Abs));
        var sum = 0.0;
        var peak = 0.0;
        var peakAt = -1;
        for (var i = 0; i < expected.Length; i++)
        {
            var difference = Math.Abs((double)expected[i] - actual[i]);
            if (double.IsNaN(difference))
            {
                difference = double.PositiveInfinity;
            }

            sum += difference * difference;
            if (difference > peak)
            {
                peak = difference;
                peakAt = i;
            }
        }

        var rms = expected.Length == 0 ? 0 : Math.Sqrt(sum / expected.Length);
        Assert.True(rms < scale * Math.Pow(2, -15) / Math.Sqrt(12) && peak < scale * Math.Pow(2, -14),
            $"{what}: RMS {rms:E3}, peak {peak:E3} at sample {peakAt}, of {scale:F2}");
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Fixtures_decode_as_mpg123_does(string name)
    {
        var (decoder, stream) = OpenFixture(name);
        var expected = Expected(name, stream);
        Assert.Equal(Mp3Reference.Of(name).Channels, decoder.Channels);
        Assert.Equal(expected.Length / decoder.Channels, decoder.Frames);
        AssertWithinIsoBounds(expected, ReadAll(decoder), name);
    }
}
