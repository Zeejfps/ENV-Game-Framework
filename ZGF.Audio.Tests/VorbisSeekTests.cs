using ZGF.Audio.Decoding;
using ZGF.Audio.Decoding.Ogg;
using ZGF.Audio.Decoding.Vorbis;

namespace ZGF.Audio.Tests;

/// <summary>Seeking (milestone 5): a seek decodes the same packets with the same overlap as reading straight through
/// does, so what it reads is bit for bit what reading from the start reads there. Reads are unclamped throughout.</summary>
public class VorbisSeekTests
{
    private static float[] Straight(string name) => VorbisDecoderTests.ReadAll(VorbisDecoderTests.OpenFixture(name).Decoder);

    private static float[] Straight(byte[] file) => VorbisDecoderTests.ReadAll(VorbisDecoderTests.Open(file).Decoder);

    // Reads `count` frames from where the decoder is, in reads of at most `step`.
    private static float[] ReadFrames(VorbisDecoder decoder, int count, int step = int.MaxValue)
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

    private static long ReadAllCounting(VorbisDecoder decoder)
    {
        VorbisDecoderTests.ReadAll(decoder);
        return decoder.PacketsRead;
    }

    private static void AssertSeeksMatch(VorbisDecoder decoder, float[] all, IEnumerable<long> targets, int length = 700)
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

    [Fact]
    public void Seeking_to_every_frame_of_a_short_file_gives_what_reading_from_the_start_does()
    {
        const string name = "short-mono-44k";
        var all = Straight(name);
        var decoder = VorbisDecoderTests.OpenFixture(name).Decoder;
        var one = new float[1];
        for (var frame = 0; frame < decoder.Frames; frame++)
        {
            decoder.Seek(frame);
            Assert.Equal(1, decoder.ReadUnclamped(one));
            Assert.Equal(all[frame], one[0]);
        }
    }

    [Theory]
    [InlineData("sine-stereo-44k")]
    [InlineData("sweep-stereo-48k-q10")]
    [InlineData("start-trimmed")]
    [InlineData("start-offset")]
    [InlineData("long-mono-8k-q3")]
    [InlineData("truncated")]
    [InlineData("layout-8")]
    public void Seeking_anywhere_gives_what_reading_from_the_start_does(string name)
    {
        var all = Straight(name);
        var decoder = VorbisDecoderTests.OpenFixture(name).Decoder;
        var frames = decoder.Frames;
        var random = new Random(name.Length);
        var targets = new List<long> { 0, 1, frames - 1, frames, 127, 128, 129, 1023, 1024, 1025, 2047, 2048 };
        targets.AddRange(Enumerable.Range(0, 40).Select(_ => (long)random.Next((int)frames)));
        AssertSeeksMatch(decoder, all, targets.Where(t => t <= frames));
    }

    [Theory]
    [InlineData("odd-length-stereo-44k")]
    [InlineData("long-mono-8k-q3")]
    public void Seeking_to_every_frame_of_the_last_packets_gives_what_reading_does(string name)
    {
        // The end is trimmed inside the last packet; the last few thousand frames cover it and the packets before.
        var all = Straight(name);
        var decoder = VorbisDecoderTests.OpenFixture(name).Decoder;
        var frames = decoder.Frames;
        AssertSeeksMatch(decoder, all, Enumerable.Range(1, 2500).Select(k => frames - k), length: 3);
    }

    [Theory]
    [InlineData("synthetic-submaps")]
    [InlineData("synthetic-type2-unaligned")]
    [InlineData("synthetic-residue-edges")]
    public void Seeking_through_many_anchors_gives_what_reading_does(string name)
    {
        var all = Straight(name);
        var (decoder, timeline) = VorbisDecoderTests.OpenFixture(name);
        Assert.True(timeline.Anchors > 20);
        var random = new Random(3);
        AssertSeeksMatch(decoder, all, Enumerable.Range(0, 60).Select(_ => random.NextInt64(decoder.Frames + 1)));
    }

    [Theory]
    [InlineData("synthetic-submaps")]
    [InlineData("long-mono-8k-q3")]
    public void A_seek_reads_from_the_anchor_before_its_target_not_from_the_start(string name)
    {
        // Anchors are at least 4096 decoded frames apart; a short block gives the fewest frames, a quarter of each of
        // two short blocks. So a seek reads at most that many packets past its anchor, plus the anchor's predecessor,
        // and the packet the target is in.
        var file = File.ReadAllBytes(OggBuild.FixturePath(name + ".ogg"));
        var budget = new SourceBudget(long.MaxValue);
        var stream = OggStream.FindVorbis(file, budget, CancellationToken.None);
        var shortBlock = VorbisSetup.Read(file, stream, AudioOpenLimits.Default, budget, CancellationToken.None).ShortBlock;
        var decoder = VorbisDecoderTests.Open(file).Decoder;
        var most = 4096 / (shortBlock / 2) + 3;
        Assert.True(VorbisDecoderTests.Open(file).Decoder is var whole && ReadAllCounting(whole) > 2 * most);
        var one = new float[decoder.Channels];
        foreach (var target in new[] { decoder.Frames - 1, decoder.Frames / 2, decoder.Frames * 3 / 4 })
        {
            // Seek and the first read together, wherever the work falls between them.
            var before = decoder.PacketsRead;
            decoder.Seek(target);
            Assert.Equal(1, decoder.ReadUnclamped(one));
            Assert.InRange(decoder.PacketsRead - before, 1, most);
        }
    }

    [Fact]
    public void Seeking_where_packets_around_anchors_are_skipped_gives_what_reading_does()
    {
        // Every fifth packet skipped (empty, not audio, or a mode past the last), so anchors' predecessors are often
        // followed, or preceded, by packets that decode nothing.
        var setup = VorbisSynthetic.Mono(residueType: 2, shortMultiplier: 1, longMultiplier: 4) with
        {
            Modes = [(false, 0), (true, 1), (false, 0)],
        };
        var packets = VorbisSynthetic.Packets(setup, seed: 21);
        byte[][] skipped = [[], [0x01], [0x06]];
        for (var at = packets.Count - 1; at > 0; at -= 5)
        {
            packets.Insert(at, (skipped[at % 3], null));
        }

        var file = VorbisSynthetic.Stream(setup, packets, 21);
        var all = Straight(file);
        var (decoder, timeline) = VorbisDecoderTests.Open(file);
        Assert.True(timeline.Anchors > 20);
        var random = new Random(4);
        AssertSeeksMatch(decoder, all, Enumerable.Range(0, 80).Select(_ => random.NextInt64(decoder.Frames + 1)));
    }

    [Fact]
    public void Seeks_past_either_end_are_clamped_and_seeking_after_the_end_reads_again()
    {
        const string name = "odd-length-stereo-44k";
        var all = Straight(name);
        var decoder = VorbisDecoderTests.OpenFixture(name).Decoder;
        decoder.Seek(-50);
        Assert.Equal(0, decoder.Position);
        decoder.Seek(decoder.Frames + 50);
        Assert.Equal(decoder.Frames, decoder.Position);
        Assert.Equal(0, decoder.Read(new float[20]));
        decoder.Seek(decoder.Frames - 3);
        var tail = new float[6];
        Assert.Equal(3, decoder.ReadUnclamped(tail));
        Assert.Equal(all[^6..], tail);
        decoder.Seek(0);
        Assert.Equal(all, VorbisDecoderTests.ReadAll(decoder));
    }

    [Fact]
    public void Looping_back_to_the_start_repeats_the_reference_exactly()
    {
        const string name = "odd-length-stereo-44k";
        var reference = VorbisReference.Of(name).Samples;
        var decoder = VorbisDecoderTests.OpenFixture(name).Decoder;
        var looped = new List<float>();
        for (var loop = 0; loop < 3; loop++)
        {
            decoder.Seek(0);
            looped.AddRange(VorbisDecoderTests.ReadAll(decoder, frames: 997));
        }

        VorbisDecoderTests.AssertClose([.. reference, .. reference, .. reference], [.. looped], name);
    }

    [Fact]
    public void Two_decoders_of_one_source_go_their_own_ways()
    {
        // One source's stream, setup, synthesis and timeline, as every voice of a source shares them; reads and seeks
        // interleaved, each decoder left holding decoded frames not yet read when the other goes.
        const string name = "synthetic-submaps";
        var whole = Straight(name);
        var file = File.ReadAllBytes(OggBuild.FixturePath(name + ".ogg"));
        var limits = AudioOpenLimits.Default;
        var budget = new SourceBudget(limits.MostSourceBytes);
        var stream = OggStream.FindVorbis(file, budget, CancellationToken.None);
        var setup = VorbisSetup.Read(file, stream, limits, budget, CancellationToken.None);
        var synthesis = VorbisSynthesis.Build(setup, budget);
        var timeline = VorbisTimeline.Read(file, stream, setup, limits, budget, CancellationToken.None);
        var a = new VorbisDecoder(file, stream, setup, synthesis, timeline);
        var b = new VorbisDecoder(file, stream, setup, synthesis, timeline);
        var channels = a.Channels;

        void Step(VorbisDecoder decoder, int frames)
        {
            var at = decoder.Position;
            var count = (int)Math.Min(frames, decoder.Frames - at);
            Assert.True(whole.AsSpan((int)at * channels, count * channels).SequenceEqual(ReadFrames(decoder, count)),
                $"reading from {at}");
        }

        var random = new Random(5);
        b.Seek(50000);
        for (var i = 0; i < 60; i++)
        {
            Step(a, 37 + random.Next(300));
            Step(b, 37 + random.Next(300));
            if (i % 7 == 3)
            {
                a.Seek(random.NextInt64(a.Frames));
            }

            if (i % 11 == 5)
            {
                b.Seek(random.NextInt64(b.Frames));
            }
        }
    }

    [Fact]
    public void Reading_and_seeking_allocate_nothing()
    {
        // From a new decoder: nothing a seek uses is made on first use.
        var decoder = VorbisDecoderTests.OpenFixture("synthetic-submaps").Decoder;
        var buffer = new float[512];
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 40; i++)
        {
            decoder.Seek(i * 4111);
            decoder.Read(buffer);
        }

        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }
}
