using System.Text.Json;
using ZGF.Audio.Decoding;
using ZGF.Audio.Decoding.Ogg;
using ZGF.Audio.Decoding.Vorbis;

namespace ZGF.Audio.Tests;

public class VorbisTimelineTests
{
    // The identification header's block sizes: 256 and 2048.
    private const int Short = 256;
    private const int Long = 2048;

    /// <summary>A setup with a short mode (0) and a long mode (1).</summary>
    private static readonly TestSetup TwoModes = VorbisBuild.Minimal() with { Modes = [(false, 0), (true, 0)] };

    // Audio packets of TwoModes, a bit each for type and mode, then a long block's two window flags.
    private static readonly byte[] S = [0b0000];
    private static readonly byte[] L = [0b1110];

    private static readonly CancellationToken Cancelled = new(canceled: true);

    /// <summary>What the plan says the decoder yields after each packet: nothing for the first, then a quarter of
    /// each of the two blocks that overlap; packets that aren't audio yield nothing and change nothing.</summary>
    private static long[] Decoded(IReadOnlyList<byte[]> audio, Func<byte[], int?>? blockOf = null)
    {
        blockOf ??= packet => packet.Length > 0 && (packet[0] & 1) == 0 ? (packet[0] & 2) != 0 ? Long : Short : null;
        var decoded = new long[audio.Count];
        var previous = 0;
        long total = 0;
        for (var k = 0; k < audio.Count; k++)
        {
            var block = blockOf(audio[k]);
            if (block != null)
            {
                var size = block.Value;
                total += previous == 0 ? 0 : previous / 4 + size / 4;
                previous = size;
            }

            decoded[k] = total;
        }

        return decoded;
    }

    /// <summary>The headers as encoders lay them out, then <paramref name="audio"/>, <paramref name="perPage"/> to a
    /// page, each page's granule <paramref name="granuleOf"/> of its last audio packet's index.</summary>
    private static byte[] Stream(IReadOnlyList<byte[]> audio, Func<int, long> granuleOf, int perPage = 1, bool eos = true,
        TestSetup? setup = null, uint rate = 44100, int segmentsPerPage = 255)
    {
        var breaks = new HashSet<int> { 0, 2 };
        for (var i = perPage - 1; i < audio.Count; i += perPage)
        {
            breaks.Add(3 + i);
        }

        setup ??= TwoModes;
        var pages = OggBuild.Stream(1, [VorbisBuild.Id(rate: rate), VorbisBuild.Comment(), setup.Packet(), .. audio],
            segmentsPerPage, breakAfter: breaks, granuleOf: i => i <= 2 ? 0 : granuleOf(i - 3), eos: eos);
        return OggBuild.File(pages);
    }

    private static VorbisTimeline Timeline(byte[] file, AudioOpenLimits? limits = null, CancellationToken ct = default,
        SourceBudget? budget = null)
    {
        limits ??= AudioOpenLimits.Default;
        budget ??= new SourceBudget(limits.MostSourceBytes);
        var stream = OggStream.FindVorbis(file, budget, CancellationToken.None);
        var setup = VorbisSetup.Read(file, stream, limits, budget, CancellationToken.None);
        return VorbisTimeline.Read(file, stream, setup, limits, budget, ct);
    }

    private static void Malformed(byte[] file) => Assert.Throws<AudioFormatException>(() => Timeline(file));

    private static byte[][] Shorts(int count) => Enumerable.Repeat(S, count).ToArray();

    [Fact]
    public void Granules_that_match_the_packets_play_every_decoded_frame()
    {
        var audio = Shorts(10);
        var d = Decoded(audio);
        var timeline = Timeline(Stream(audio, k => d[k]));
        Assert.Equal(9 * 128, timeline.Frames);
        Assert.Equal(0, timeline.Discard);
        Assert.True(timeline.Gapless);
    }

    [Fact]
    public void Long_and_short_blocks_yield_a_quarter_of_each_of_the_two_they_join()
    {
        byte[][] audio = [S, L, L, S, S, L, S];
        var d = Decoded(audio);
        Assert.Equal([0, 64 + 512, 576 + 1024, 1600 + 512 + 64, 2176 + 128, 2304 + 576, 2880 + 576], d);
        Assert.Equal(d[^1], Timeline(Stream(audio, k => d[k])).Frames);
    }

    [Fact]
    public void Packets_that_arent_audio_yield_nothing_and_leave_the_block_before_as_it_was()
    {
        // With three modes a packet takes two mode bits; mode 3 doesn't exist.
        var three = TwoModes with { Modes = [(false, 0), (true, 0), (false, 0)] };
        byte[] shortOf3 = [0b000];
        byte[] longOf3 = [0b11010];
        byte[] noMode = [0b110];
        byte[] notAudio = [0b1];
        byte[][] audio = [shortOf3, longOf3, notAudio, [], noMode, shortOf3];

        // As if the three were not there: 0, then 64 + 512, then 512 + 64.
        var granules = new long[] { 0, 576, 576, 576, 576, 1152 };
        var timeline = Timeline(Stream(audio, k => granules[k], setup: three));
        Assert.Equal(1152, timeline.Frames);
    }

    [Fact]
    public void A_long_block_prefix_cut_before_its_last_window_flag_is_skipped()
    {
        // With 33 modes a mode takes 6 bits: a long block's prefix is 9 bits, past one byte.
        var many = TwoModes with { Modes = [(false, 0), (true, 0), .. Enumerable.Repeat((false, 0), 31)] };
        byte[] shortOf33 = [0x00];
        byte[] longCut = [0x82];
        byte[] longWhole = [0x82, 0x01];
        int? BlockOf(byte[] packet) => packet.Length == 2 ? Long : packet[0] == 0x82 ? null : Short;

        byte[][] skipped = [shortOf33, longCut, shortOf33];
        Assert.Equal([0, 0, 128], Decoded(skipped, BlockOf));
        Assert.Equal(128, Timeline(Stream(skipped, k => Decoded(skipped, BlockOf)[k], setup: many)).Frames);

        byte[][] whole = [shortOf33, longWhole, shortOf33, shortOf33];
        var d = Decoded(whole, BlockOf);
        Assert.Equal([0, 576, 1152, 1280], d);
        Assert.Equal(1280, Timeline(Stream(whole, k => d[k], setup: many)).Frames);
    }

    [Fact]
    public void Middle_granules_that_disagree_with_the_packets_change_nothing()
    {
        var audio = Shorts(10);
        var d = Decoded(audio);
        var exact = Timeline(Stream(audio, k => d[k]));
        var off = Timeline(Stream(audio, k => k is > 0 and < 9 ? d[k] + 60 : d[k]));
        Assert.Equal(exact.Frames, off.Frames);
        Assert.Equal(exact.Discard, off.Discard);
    }

    [Fact]
    public void The_largest_packet_is_the_longest_whole_one()
    {
        // Unequal packets, one spanning pages, and a cut-short stream whose open last packet is longer than any.
        byte[] Padded(byte[] prefix, int length) => [.. prefix, .. new byte[length - 1]];
        byte[][] audio = [Padded(S, 30), Padded(S, 900), Padded(L, 77), Padded(S, 5)];
        var d = Decoded(audio);
        Assert.Equal(900, Timeline(Stream(audio, k => d[k], segmentsPerPage: 2)).LargestPacket);

        var file = Stream([.. audio, Padded(S, 2000)], k => k < 4 ? d[k] : d[^1] + 128, perPage: 1, segmentsPerPage: 2, eos: false);
        var cut = file[..^300];
        Assert.Equal(900, Timeline(cut).LargestPacket);
    }

    [Fact]
    public void The_timeline_holds_at_its_budget_peak_and_fails_one_byte_below()
    {
        byte[][] audio = [.. Enumerable.Range(0, 3000).Select(i => i % 7 == 3 ? L : S)];
        var d = Decoded(audio);
        var file = Stream(audio, k => d[k], perPage: 50);
        var stream = OggStream.FindVorbis(file, new SourceBudget(long.MaxValue), CancellationToken.None);
        var setup = VorbisSetup.Read(file, stream, AudioOpenLimits.Default, new SourceBudget(long.MaxValue), CancellationToken.None);
        VorbisTimeline Read(long most, out SourceBudget budget)
        {
            budget = new SourceBudget(most);
            return VorbisTimeline.Read(file, stream, setup, AudioOpenLimits.Default, budget, CancellationToken.None);
        }

        Read(long.MaxValue, out var measured);
        Read(measured.Peak, out _);
        Assert.Equal(AudioLimit.SourceMemory, Assert.Throws<AudioLimitException>(() => Read(measured.Peak - 1, out _)).Limit);
    }

    [Fact]
    public void A_first_granule_below_the_packets_drops_that_many_frames_from_the_start()
    {
        // Five packets on the first page, as encoders fill it: its granule says its 512 frames end at 212.
        var audio = Shorts(10);
        var d = Decoded(audio);
        var timeline = Timeline(Stream(audio, k => d[k] - 300, perPage: 5));
        Assert.Equal(300, timeline.Discard);
        Assert.Equal(d[^1] - 300, timeline.Frames);
        Assert.True(timeline.Gapless);
    }

    [Fact]
    public void A_first_granule_above_the_packets_is_an_origin_not_more_frames()
    {
        var audio = Shorts(10);
        var d = Decoded(audio);
        var timeline = Timeline(Stream(audio, k => d[k] + 5000));
        Assert.Equal(0, timeline.Discard);
        Assert.Equal(d[^1], timeline.Frames);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(-50, true)]
    [InlineData(-128, true)]
    [InlineData(-129, false)]
    [InlineData(1, false)]
    public void The_last_granule_may_trim_only_inside_the_last_packet(int offset, bool reads)
    {
        // The last packet yields 128 frames: the end may fall anywhere from its start to its end. Two packets a page, so
        // an end before the last packet still doesn't go back past the page before.
        var audio = Shorts(10);
        var d = Decoded(audio);
        var file = Stream(audio, k => k == audio.Length - 1 ? d[k] + offset : d[k], perPage: 2);
        if (reads)
        {
            Assert.Equal(d[^1] + offset, Timeline(file).Frames);
        }
        else
        {
            Malformed(file);
        }
    }

    [Fact]
    public void One_page_short_of_its_packets_trims_its_end_and_one_page_past_them_starts_later()
    {
        var audio = Shorts(10);
        var d = Decoded(audio);

        // Every packet on the EOS page: its granule is the only one.
        var trimmed = Timeline(Stream(audio, _ => d[^1] - 100, perPage: audio.Length));
        Assert.Equal(0, trimmed.Discard);
        Assert.Equal(d[^1] - 100, trimmed.Frames);

        var later = Timeline(Stream(audio, _ => d[^1] + 77, perPage: audio.Length));
        Assert.Equal(0, later.Discard);
        Assert.Equal(d[^1], later.Frames);
    }

    [Fact]
    public void A_stream_cut_short_plays_what_its_packets_yield_past_the_discard()
    {
        var audio = Shorts(10);
        var d = Decoded(audio);
        var cut = Timeline(Stream(audio, k => d[k] - 300, perPage: 5, eos: false));
        Assert.False(cut.Gapless);
        Assert.Equal(300, cut.Discard);
        Assert.Equal(d[^1] - 300, cut.Frames);

        // Discarding more than it yields.
        // Discarding all it yields: 3 packets yield 256 frames, the first page's granule says they end at 0. (A granule
        // can't be negative, so the discard never passes what the packets up to it yield.)
        var none = Timeline(Stream(Shorts(3), _ => 0, perPage: 3, eos: false));
        Assert.Equal(256, none.Discard);
        Assert.Equal(0, none.Frames);
    }

    [Fact]
    public void Granules_near_the_largest_are_malformed_not_an_overflow()
    {
        var audio = Shorts(10);
        Malformed(Stream(audio, k => k == audio.Length - 1 ? long.MaxValue : (1L << 62) + 128 * k));
        Malformed(Stream(audio, _ => long.MaxValue));
    }

    [Fact]
    public void A_stream_playing_past_the_longest_allowed_is_too_large()
    {
        // 1152 frames at 8 kHz: exactly 0.144 s.
        var audio = Shorts(10);
        var d = Decoded(audio);
        var file = Stream(audio, k => d[k], rate: 8000);
        Assert.Equal(1152, Timeline(file, AudioOpenLimits.Default with { Longest = TimeSpan.FromTicks(1_440_000) }).Frames);
        Assert.Equal(AudioLimit.Duration, Assert.Throws<AudioLimitException>(() =>
            Timeline(file, AudioOpenLimits.Default with { Longest = TimeSpan.FromTicks(1_439_999) })).Limit);
    }

    [Fact]
    public void Anchors_begin_where_packets_output_begins_and_lie_close_before_any_frame()
    {
        byte[][] audio = [.. Enumerable.Range(0, 3000).Select(i => i % 7 == 3 ? L : S)];
        var d = Decoded(audio);
        var timeline = Timeline(Stream(audio, k => Math.Max(0, d[k] - 1000), perPage: 50));
        var starts = d.ToHashSet();
        foreach (var frame in new long[] { 0, 1, 4095, 4096, 100_000, timeline.Frames - 1, timeline.Frames, timeline.Frames + 5, -3 })
        {
            var (anchor, target) = timeline.AnchorFor(frame);
            Assert.Equal(Math.Clamp(frame, 0, timeline.Frames) + 1000, target.Value);
            Assert.Contains(anchor.Begins.Value, starts);
            Assert.InRange(target.Value - anchor.Begins.Value, 0, 4096 + Long);
        }
    }

    [Fact]
    public void Each_anchor_names_the_packet_before_the_one_it_begins_at()
    {
        // Packets of 300 to 1100 bytes over pages of two segments, so most span pages and runs of pages end no packet
        // (granule -1); every ninth isn't audio, and anchors land around them.
        var random = new Random(7);
        byte[][] audio = [.. Enumerable.Range(0, 1200).Select(i =>
            (byte[])[.. i % 9 == 4 ? [0b1] : i % 5 == 2 ? L : S, .. new byte[random.Next(300, 1100)]])];
        var d = Decoded(audio);
        var file = Stream(audio, k => d[k], perPage: 1, segmentsPerPage: 2);
        var budget = new SourceBudget(long.MaxValue);
        var stream = OggStream.FindVorbis(file, budget, CancellationToken.None);
        var setup = VorbisSetup.Read(file, stream, AudioOpenLimits.Default, budget, CancellationToken.None);
        var timeline = VorbisTimeline.Read(file, stream, setup, AudioOpenLimits.Default, budget, CancellationToken.None);

        // Every audio packet's start, as a reader hands them out, and the frames decoded once it is.
        var reader = new OggPackets(file, stream, CancellationToken.None);
        reader.MoveTo(setup.FirstAudio);
        var after = new Dictionary<OggPackets.PacketStart, long>();
        for (var k = 0; reader.TryNext([], out var packet); k++)
        {
            after[packet.Start] = d[k];
        }

        Assert.Equal(audio.Length, after.Count);
        Assert.True(timeline.Anchors > 10);
        var seen = new HashSet<long>();
        for (var frame = 0L; frame <= timeline.Frames; frame += 997)
        {
            var (anchor, target) = timeline.AnchorFor(frame);
            Assert.True(after.TryGetValue(anchor.Predecessor, out var begins), $"no packet starts where the anchor for {frame} says");
            Assert.Equal(begins, anchor.Begins.Value);
            Assert.InRange(target.Value - begins, 0, 4096 + Long);
            seen.Add(begins);
        }

        Assert.True(seen.Count > 10);
    }

    [Fact]
    public void A_very_long_stream_has_at_most_65536_anchors()
    {
        // 270,000 long blocks of 1024 frames: past 65536 anchors at the least spacing of 4096.
        var audio = Enumerable.Repeat(L, 270_000).ToArray();
        var budget = new SourceBudget(long.MaxValue);
        var timeline = Timeline(Stream(audio, k => 1024L * k, perPage: 255), budget: budget);
        Assert.Equal(1024L * 269_999, timeline.Frames);
        Assert.InRange(timeline.Anchors, 2, 65_536);
        var (anchor, target) = timeline.AnchorFor(timeline.Frames);
        Assert.InRange(target.Value - anchor.Begins.Value, 0, timeline.Frames / 65_535 + 2 * Long);
    }

    [Theory]
    [InlineData(2047, false)]
    [InlineData(2048, true)]
    public void Both_passes_check_cancellation_every_4096_packets_walked(int packets, bool cancels)
    {
        // Packets counted over both passes: the second pass reaches 4096 first.
        var audio = Shorts(packets);
        var d = Decoded(audio);
        var file = Stream(audio, k => d[k], perPage: 255);
        if (cancels)
        {
            Assert.ThrowsAny<OperationCanceledException>(() => Timeline(file, ct: Cancelled));
        }
        else
        {
            Timeline(file, ct: Cancelled);
        }
    }

    [Fact]
    public void The_first_pass_checks_cancellation_before_it_judges_the_granules()
    {
        // A last granule past the last packet: malformed once the first pass ends, unless cancelled inside it.
        var audio = Shorts(5000);
        var d = Decoded(audio);
        var file = Stream(audio, k => k == audio.Length - 1 ? d[k] + 1 : d[k], perPage: 255);
        Assert.Throws<AudioFormatException>(() => Timeline(file));
        Assert.ThrowsAny<OperationCanceledException>(() => Timeline(file, ct: Cancelled));
    }

    [Fact]
    public void Everything_reading_the_timeline_allocates_is_taken_from_the_budget_first()
    {
        byte[][] audio = [.. Enumerable.Range(0, 3000).Select(i => i % 7 == 3 ? L : S)];
        var d = Decoded(audio);
        var file = Stream(audio, k => d[k], perPage: 50);
        var budget = new SourceBudget(long.MaxValue);
        var stream = OggStream.FindVorbis(file, budget, CancellationToken.None);
        var setup = VorbisSetup.Read(file, stream, AudioOpenLimits.Default, budget, CancellationToken.None);
        VorbisTimeline.Read(file, stream, setup, AudioOpenLimits.Default, new SourceBudget(long.MaxValue), CancellationToken.None);

        var taken = budget.Taken;
        var held = budget.Held;
        var before = GC.GetAllocatedBytesForCurrentThread();
        var timeline = VorbisTimeline.Read(file, stream, setup, AudioOpenLimits.Default, budget, CancellationToken.None);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated <= budget.Taken - taken, $"Allocated {allocated} bytes, took {budget.Taken - taken}.");
        Assert.Equal(budget.Held - held, timeline.Bytes);
    }

    public static TheoryData<string> Fixtures =>
    [
        "sine-stereo-44k", "noise-mono-8k-qm1", "sweep-stereo-22k-q3", "sweep-stereo-48k-q10", "tone-mono-96k-q3",
        "clicks-stereo-44k-q5", "short-mono-44k", "odd-length-stereo-44k", "silence-stereo-44k", "layout-3", "layout-4",
        "layout-5", "layout-6", "layout-7", "layout-8", "start-trimmed", "start-offset", "long-mono-8k-q3", "truncated",
    ];

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Real_files_play_as_many_frames_as_libvorbisfile_says(string name)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(OggBuild.FixturePath(name + ".json")));
        var timeline = Timeline(File.ReadAllBytes(OggBuild.FixturePath(name + ".ogg")));
        Assert.Equal(json.RootElement.GetProperty("pcm_total").GetInt64(), timeline.Frames);
        Assert.Equal(name != "truncated", timeline.Gapless);

        // Their sources' granules all moved, from a first audio page that isn't the last.
        Assert.Equal(name == "start-trimmed" ? 300 : 0, timeline.Discard);
    }
}
