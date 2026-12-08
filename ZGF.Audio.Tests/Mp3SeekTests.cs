using ZGF.Audio.Decoding.Mp3;

namespace ZGF.Audio.Tests;

/// <summary>Seeking: decoding starts at the earliest frame whose granules the target depends on, with the reservoir as
/// reading from the start leaves it, so what a seek reads is bit for bit what reading from the start reads there.
/// Reads are unclamped throughout.</summary>
public class Mp3SeekTests
{
    private static float[] Straight(string name) => Mp3DecoderTests.ReadAll(Mp3DecoderTests.OpenFixture(name).Decoder);

    private static float[] ReadFrames(Mp3Decoder decoder, int count, int step = int.MaxValue)
    {
        var channels = decoder.Channels;
        var got = new float[count * channels];
        var at = 0;
        while (at < count)
        {
            var read = decoder.ReadUnclamped(got.AsSpan(at * channels, Math.Min(step, count - at) * channels));
            Assert.True(read > 0);
            at += read;
        }

        return got;
    }

    private static void AssertSeeksMatch(Mp3Decoder decoder, float[] all, IEnumerable<long> targets, int length = 700)
    {
        var channels = decoder.Channels;
        foreach (var target in targets)
        {
            decoder.Seek(target);
            var clamped = Math.Clamp(target, 0, decoder.Frames);
            Assert.Equal(clamped, decoder.Position);
            var count = (int)Math.Min(length, decoder.Frames - clamped);
            Assert.True(all.AsSpan((int)clamped * channels, count * channels).SequenceEqual(ReadFrames(decoder, count, step: 333)),
                $"seeking to {target}");
        }
    }

    // The played frames on each side of every MPEG frame's first sample, and the source's ends.
    private static IEnumerable<long> FrameEdges(Mp3Stream stream)
    {
        for (var k = 0; k <= stream.FrameCount + 1; k++)
        {
            var first = (long)k * stream.SamplesPerFrame - stream.Start;
            foreach (var target in new[] { first - 1, first, first + 1 })
            {
                if (target >= 0 && target <= stream.Frames)
                {
                    yield return target;
                }
            }
        }

        yield return stream.Frames - 1;
        yield return stream.Frames;
    }

    [Theory]
    [MemberData(nameof(Mp3DecoderTests.Fixtures), MemberType = typeof(Mp3DecoderTests))]
    public void Seeking_to_each_frame_edge_gives_what_reading_from_the_start_does(string name)
    {
        var all = Straight(name);
        var (decoder, stream) = Mp3DecoderTests.OpenFixture(name);
        AssertSeeksMatch(decoder, all, FrameEdges(stream));
    }

    [Theory]
    [InlineData("low-stereo-8k")]
    [InlineData("clicks-mono-24k")]
    [InlineData("short-mono-44k")]
    [InlineData("crc-stereo-44k")]
    public void Seeking_to_every_frame_gives_what_reading_from_the_start_does(string name)
    {
        // At 8 kb/s a frame's main data begins up to dozens of frames back, so the reservoir a seek fills matters at
        // every target; short blocks lean on the overlap and the filterbank's history most.
        var all = Straight(name);
        var decoder = Mp3DecoderTests.OpenFixture(name).Decoder;
        var channels = decoder.Channels;
        var one = new float[channels];
        for (var frame = 0; frame < decoder.Frames; frame++)
        {
            decoder.Seek(frame);
            Assert.Equal(1, decoder.ReadUnclamped(one));
            for (var c = 0; c < channels; c++)
            {
                Assert.True(all[frame * channels + c].Equals(one[c]), $"frame {frame}, channel {c}");
            }
        }
    }

    [Fact]
    public void Seeks_at_random_through_a_long_file_match()
    {
        const string name = "long-mono-8k";
        var all = Straight(name);
        var decoder = Mp3DecoderTests.OpenFixture(name).Decoder;
        var random = new Random(5);
        AssertSeeksMatch(decoder, all, Enumerable.Range(0, 300).Select(_ => (long)random.Next((int)decoder.Frames)), length: 2000);
    }

    [Fact]
    public void Seeks_past_either_end_are_clamped()
    {
        var all = Straight("sine-stereo-44k");
        var decoder = Mp3DecoderTests.OpenFixture("sine-stereo-44k").Decoder;
        AssertSeeksMatch(decoder, all, [-1, long.MinValue, decoder.Frames + 1, long.MaxValue, 0]);
        decoder.Seek(decoder.Frames + 10);
        Assert.Equal(0, decoder.ReadUnclamped(new float[64]));
    }

    [Fact]
    public void Reading_on_past_the_end_and_seeking_back_reads_it_again()
    {
        var all = Straight("vbr-stereo-44k-v0");
        var decoder = Mp3DecoderTests.OpenFixture("vbr-stereo-44k-v0").Decoder;
        for (var loop = 0; loop < 3; loop++)
        {
            Assert.Equal(all, Mp3DecoderTests.ReadAll(decoder));
            decoder.Seek(0);
        }
    }

    [Theory]
    [InlineData("sine-stereo-44k", 2)]
    [InlineData("noise-mono-22k", 3)]
    [InlineData("long-mono-8k", 3)]
    public void A_seek_decodes_only_the_frames_its_target_depends_on(string name, int most)
    {
        // MPEG-1's frame of two granules needs the frame before; MPEG-2's granule a frame needs the two before.
        var decoder = Mp3DecoderTests.OpenFixture(name).Decoder;
        var random = new Random(3);
        for (var i = 0; i < 50; i++)
        {
            decoder.Seek(random.Next((int)decoder.Frames));
            var before = decoder.FramesDecoded;
            decoder.ReadUnclamped(new float[decoder.Channels]);
            Assert.InRange(decoder.FramesDecoded - before, 1, most + 1);
        }
    }

    [Fact]
    public void Two_decoders_over_one_source_keep_their_own_places()
    {
        var all = Straight("clicks-stereo-44k");
        var source = Assert.IsType<AudioOpen.Opened>(AudioOpener.Open(Mp3Reference.File("clicks-stereo-44k"),
            AudioOpenLimits.Default, CancellationToken.None)).Source;
        var first = (Mp3Decoder)source.NewDecoder();
        var second = (Mp3Decoder)source.NewDecoder();
        second.Seek(5000);
        var a = new float[2 * 300];
        var b = new float[2 * 300];
        for (var i = 0; i < 10; i++)
        {
            first.ReadUnclamped(a);
            second.ReadUnclamped(b);
            Assert.Equal(all.AsSpan(i * 600, 600).ToArray(), a);
            Assert.Equal(all.AsSpan(10_000 + i * 600, 600).ToArray(), b);
        }
    }

    [Fact]
    public void Reading_and_seeking_allocate_nothing()
    {
        var decoder = Mp3DecoderTests.OpenFixture("clicks-stereo-44k").Decoder;
        var buffer = new float[2 * 1000];
        decoder.Read(buffer);
        decoder.Seek(9000);
        decoder.Read(buffer);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 20; i++)
        {
            decoder.Seek(i * 600);
            decoder.Read(buffer);
        }

        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }
}
