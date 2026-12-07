using System.Text.Json;
using ZGF.Audio.Decoding;
using ZGF.Audio.Decoding.Ogg;
using ZGF.Audio.Decoding.Vorbis;

namespace ZGF.Audio.Tests;

/// <summary>A fixture's reference decode, from libvorbisfile (tools/vorbis-ref.c).</summary>
internal sealed record VorbisReference(int Channels, int Rate, long Frames, float[] Samples)
{
    public static VorbisReference Of(string name)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(OggBuild.FixturePath(name + ".json")));
        var root = json.RootElement;
        var bytes = File.ReadAllBytes(OggBuild.FixturePath(name + ".f32"));
        var samples = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, samples, 0, bytes.Length);
        return new VorbisReference(root.GetProperty("channels").GetInt32(), root.GetProperty("rate").GetInt32(),
            root.GetProperty("pcm_total").GetInt64(), samples);
    }
}

public class VorbisDecoderTests
{
    public static TheoryData<string> Fixtures =>
    [
        "sine-stereo-44k", "noise-mono-8k-qm1", "sweep-stereo-22k-q3", "sweep-stereo-48k-q10", "tone-mono-96k-q3",
        "clicks-stereo-44k-q5", "short-mono-44k", "odd-length-stereo-44k", "silence-stereo-44k", "layout-3", "layout-4",
        "layout-5", "layout-6", "layout-7", "layout-8", "start-trimmed", "start-offset", "long-mono-8k-q3", "truncated",
        .. VorbisSynthetic.Names,
    ];

    internal static (VorbisDecoder Decoder, VorbisTimeline Timeline) Open(byte[] file)
    {
        var limits = AudioOpenLimits.Default;
        var budget = new SourceBudget(limits.MostSourceBytes);
        var stream = OggStream.FindVorbis(file, budget, CancellationToken.None);
        var setup = VorbisSetup.Read(file, stream, limits, budget, CancellationToken.None);
        var synthesis = VorbisSynthesis.Build(setup, budget);
        var timeline = VorbisTimeline.Read(file, stream, setup, limits, budget, CancellationToken.None);
        return (new VorbisDecoder(file, stream, setup, synthesis, timeline), timeline);
    }

    internal static (VorbisDecoder Decoder, VorbisTimeline Timeline) OpenFixture(string name) =>
        Open(File.ReadAllBytes(OggBuild.FixturePath(name + ".ogg")));

    /// <summary>Reads to the end in reads of <paramref name="frames"/> frames, checking the count and that the end
    /// stays the end; unclamped unless <paramref name="clamped"/>.</summary>
    internal static float[] ReadAll(VorbisDecoder decoder, int frames = 1000, bool clamped = false)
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

    /// <summary>Within 1e-5 of the reference (ours is within 5e-7), scaled by the reference's peak where that passes 1 (float error grows
    /// with the values summed).</summary>
    internal static void AssertClose(float[] expected, float[] actual, string what)
    {
        Assert.Equal(expected.Length, actual.Length);
        var peak = 1f;
        foreach (var value in expected)
        {
            peak = Math.Max(peak, Math.Abs(value));
        }

        var worst = 0f;
        var worstAt = -1;
        for (var i = 0; i < expected.Length; i++)
        {
            // NaN compares false with everything, so a NaN difference counts as infinitely far.
            var difference = Math.Abs(expected[i] - actual[i]);
            if (float.IsNaN(difference))
            {
                difference = float.PositiveInfinity;
            }

            if (difference > worst)
            {
                worst = difference;
                worstAt = i;
            }
        }

        Assert.True(worst < 1e-5f * peak, $"{what}: off by {worst} at sample {worstAt} (peak {peak})");
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Fixtures_decode_as_libvorbis_does(string name)
    {
        if (name == "start-trimmed")
        {
            // libvorbis cuts a leading trim inside the block whose page gives the first granule (block.c clamps it
            // to that block), not from the start; the granules say the first 300 frames go. So this file's frames are
            // its untrimmed source's from 300 on, as libvorbis decodes that source, and as many as ov_pcm_total says.
            var trimmed = OpenFixture(name);
            var source = VorbisReference.Of("long-mono-8k-q3");
            Assert.Equal(VorbisReference.Of(name).Frames, trimmed.Timeline.Frames);
            AssertClose(source.Samples[300..(300 + (int)trimmed.Timeline.Frames)], ReadAll(trimmed.Decoder), name);
            return;
        }

        var reference = VorbisReference.Of(name);
        var (decoder, timeline) = OpenFixture(name);
        Assert.Equal(reference.Channels, decoder.Channels);
        Assert.Equal(reference.Frames, timeline.Frames);
        AssertClose(reference.Samples, ReadAll(decoder), name);
    }

    [Theory]
    [InlineData("sine-stereo-44k")]
    [InlineData("synthetic-submaps")]
    [InlineData("layout-3")]
    public void Reads_of_any_size_give_the_same_frames(string name)
    {
        var whole = ReadAll(OpenFixture(name).Decoder, frames: int.MaxValue / 8);
        foreach (var frames in new[] { 1, 7, 127, 128, 129, 576, 1025, 4099 })
        {
            Assert.Equal(whole, ReadAll(OpenFixture(name).Decoder, frames));
        }

        // A span that isn't a whole number of frames: as many whole frames as fit, the rest untouched.
        var (decoder, _) = OpenFixture(name);
        var channels = decoder.Channels;
        var read = new List<float>();
        var into = new float[100 * channels + channels - 1];
        while (true)
        {
            Array.Fill(into, float.MaxValue);
            var frames = decoder.ReadUnclamped(into);
            if (frames == 0)
            {
                break;
            }

            Assert.InRange(frames, 1, 100);
            Assert.All(into[(frames * channels)..], value => Assert.Equal(float.MaxValue, value));
            read.AddRange(into[..(frames * channels)]);
        }

        Assert.Equal(whole, read.ToArray());
    }

    [Fact]
    public void Reads_give_the_decode_made_finite_and_kept_to_plus_minus_one()
    {
        var unclamped = ReadAll(OpenFixture("synthetic-stereo-r2").Decoder);
        var clamped = ReadAll(OpenFixture("synthetic-stereo-r2").Decoder, clamped: true);
        Assert.Contains(unclamped, value => Math.Abs(value) > 1);
        Assert.Equal(unclamped.Select(value => Math.Clamp(value, -1f, 1f)), clamped);
    }

    [Theory]
    [InlineData("sine-stereo-44k")]
    [InlineData("tone-mono-96k-q3")]
    [InlineData("layout-8")]
    [InlineData("synthetic-submaps")]
    public void A_decoder_holds_what_BytesFor_says_and_reading_allocates_nothing(string name)
    {
        var file = File.ReadAllBytes(OggBuild.FixturePath(name + ".ogg"));
        var limits = AudioOpenLimits.Default;
        var budget = new SourceBudget(limits.MostSourceBytes);
        var stream = OggStream.FindVorbis(file, budget, CancellationToken.None);
        var setup = VorbisSetup.Read(file, stream, limits, budget, CancellationToken.None);
        var synthesis = VorbisSynthesis.Build(setup, budget);
        var timeline = VorbisTimeline.Read(file, stream, setup, limits, budget, CancellationToken.None);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var decoder = new VorbisDecoder(file, stream, setup, synthesis, timeline);
        var held = GC.GetAllocatedBytesForCurrentThread() - before;
        var said = VorbisDecoder.BytesFor(setup, timeline.LargestPacket);
        Assert.InRange(held, said - 1024, said);

        // From the first read of a new decoder: nothing it uses is made on first use.
        var into = new float[333 * decoder.Channels];
        before = GC.GetAllocatedBytesForCurrentThread();
        while (decoder.Read(into) > 0)
        {
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void A_comparison_fails_on_NaN()
    {
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertClose([0.5f], [float.NaN], "NaN"));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertClose([float.NaN], [0.5f], "NaN"));
    }

    [Fact]
    public void A_decode_past_any_float_reads_finite_and_within_one()
    {
        // Vectors of 2^200 less 0 or 1 times 2^200 (infinite as floats): infinity, or NaN (infinity less infinity), which
        // the inverse MDCT spreads over its block.
        var setup = VorbisSynthetic.Mono(residueType: 1, shortMultiplier: 2, longMultiplier: 2);
        var books = setup.Books.ToArray();
        books[3] = books[3] with { Minimum = VorbisBuild.Float(1, 200), Delta = VorbisBuild.Float(-1, 200) };
        var file = VorbisSynthetic.Stream(setup with { Books = books }, VorbisSynthetic.Packets(setup, 11), 11);

        var unclamped = ReadAll(Open(file).Decoder);
        var read = ReadAll(Open(file).Decoder, clamped: true);
        Assert.Contains(unclamped, float.IsNaN);
        Assert.Equal(unclamped.Select(value => float.IsNaN(value) ? 0f : Math.Clamp(value, -1f, 1f)), read);
    }

    public static TheoryData<string, byte[]> Skipped => new()
    {
        { "empty", [] },
        { "not audio", [0x01] },
        { "a mode past the last", [0x06] },
        { "a long prefix cut before its next-window flag", [0x82] },
    };

    [Theory]
    [MemberData(nameof(Skipped))]
    public void A_packet_skipped_leaves_the_frames_around_it_as_they_were(string what, byte[] skipped)
    {
        // Three modes (two bits) for the mode past the last, 33 (six) for the long prefix one byte holds.
        var setup = VorbisSynthetic.Mono(residueType: 1, shortMultiplier: 2, longMultiplier: 3);
        setup = what.StartsWith("a long prefix")
            ? setup with { Modes = [(false, 0), (true, 1), .. Enumerable.Repeat((false, 0), 31)] }
            : setup with { Modes = [(false, 0), (true, 1), (false, 0)] };
        var packets = VorbisSynthetic.Packets(setup, seed: 12);
        var with = packets.ToList();
        foreach (var at in new[] { 300, 120, 121, 40, 1 })
        {
            with.Insert(at, (skipped, null));
        }

        var (clean, cleanTimeline) = Open(VorbisSynthetic.Stream(setup, packets, 12));
        var (skipping, skippingTimeline) = Open(VorbisSynthetic.Stream(setup, with, 12));
        Assert.Equal(cleanTimeline.Frames, skippingTimeline.Frames);
        Assert.Equal(ReadAll(clean), ReadAll(skipping));
    }
}
