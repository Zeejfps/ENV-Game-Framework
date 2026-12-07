using ZGF.Audio.Decoding;
using ZGF.Audio.Decoding.Ogg;

namespace ZGF.Audio.Tests;

public class OggTests
{
    private static OggStream Find(byte[] file) => OggStream.FindVorbis(file, new SourceBudget(long.MaxValue), CancellationToken.None);

    private static string Malformed(byte[] file) => Assert.Throws<AudioFormatException>(() => Find(file)).Message;

    private static string Unsupported(byte[] file) => Assert.Throws<AudioUnsupportedException>(() => Find(file)).Format;

    private static List<(OggPacket Packet, byte[] Bytes)> ReadAll(byte[] file, OggStream stream)
    {
        var reader = new OggPackets(file, stream, CancellationToken.None);
        var all = new List<(OggPacket, byte[])>();
        var buffer = new byte[file.Length];
        while (reader.TryNext(buffer, out var packet))
        {
            all.Add((packet, buffer.AsSpan(0, packet.Length).ToArray()));
        }

        Assert.False(reader.TryNext(buffer, out _));
        return all;
    }

    [Fact]
    public void A_real_encoders_file_checks_out_and_gives_its_three_headers()
    {
        var file = File.ReadAllBytes(OggBuild.FixturePath("sine-stereo-44k.ogg"));
        var stream = Find(file);
        Assert.True(stream.Ended);
        Assert.Equal(file.Length, stream.End.Value);
        var packets = ReadAll(file, stream);
        Assert.Equal(30, packets[0].Packet.Length);
        Assert.Equal([1, 3, 5], packets.Take(3).Select(p => (int)p.Bytes[0]));
        Assert.True(packets[0].Packet.StartsPage);
        Assert.Equal(0, packets[0].Packet.PageGranule!.Value.Value);
        Assert.Null(packets[1].Packet.PageGranule);
        Assert.Equal(0, packets[2].Packet.PageGranule!.Value.Value);
        Assert.True(packets[3].Packet.StartsPage);
        Assert.True(packets[^1].Packet.EndsStream);
        Assert.Equal(22050, packets[^1].Packet.PageGranule!.Value.Value);
    }

    [Fact]
    public void Packets_are_rebuilt_across_pages_including_lengths_that_are_multiples_of_255()
    {
        byte[][] packets =
        [
            OggBuild.Packet(255, 9), OggBuild.Packet(510, 8), OggBuild.Packet(0, 0), OggBuild.Packet(1000, 7),
            OggBuild.Packet(3, 6),
        ];
        var file = OggBuild.File(OggBuild.Stream(5, [OggBuild.VorbisId(), .. packets], segmentsPerPage: 3));
        var read = ReadAll(file, Find(file));
        Assert.Equal(6, read.Count);
        for (var i = 0; i < packets.Length; i++)
        {
            Assert.Equal(packets[i], read[i + 1].Bytes);
        }
    }

    [Fact]
    public void A_reader_returns_to_any_packet_it_gave()
    {
        var packets = Enumerable.Range(0, 20).Select(i => OggBuild.Packet(100 + i * 37, (byte)i)).ToArray();
        var file = OggBuild.File(OggBuild.Stream(5, [OggBuild.VorbisId(), .. packets], segmentsPerPage: 4));
        var stream = Find(file);
        var all = ReadAll(file, stream);
        var reader = new OggPackets(file, stream, CancellationToken.None);
        var buffer = new byte[4096];
        foreach (var k in new[] { 7, 0, 19, 3, 20, 12 })
        {
            reader.MoveTo(all[k].Packet.Start);
            Assert.True(reader.TryNext(buffer, out var packet));
            Assert.Equal(all[k].Packet, packet);
            Assert.Equal(all[k].Bytes, buffer.AsSpan(0, packet.Length).ToArray());
        }
    }

    [Fact]
    public void A_short_buffer_gets_the_packets_first_bytes_and_its_whole_length()
    {
        var file = OggBuild.File(OggBuild.Vorbis(5, OggBuild.Packet(600, 42)));
        var reader = new OggPackets(file, Find(file), CancellationToken.None);
        var two = new byte[2];
        Assert.True(reader.TryNext(two, out _));
        Assert.True(reader.TryNext(two, out var packet));
        Assert.Equal(600, packet.Length);
        Assert.Equal(OggBuild.Packet(600, 42)[..2], two);
    }

    [Fact]
    public void Granules_and_ends_are_told_per_packet()
    {
        var pages = OggBuild.Stream(5, [OggBuild.VorbisId(), OggBuild.Packet(10, 1), OggBuild.Packet(600, 2), OggBuild.Packet(10, 3)],
            segmentsPerPage: 2, granuleOf: i => i * 100);
        var file = OggBuild.File(pages);
        var read = ReadAll(file, Find(file)).Select(r => r.Packet).ToArray();
        Assert.Equal([null, 100, null, 300], read.Select(p => p.PageGranule?.Value));
        Assert.Equal([true, false, true, false], read.Select(p => p.StartsPage));
        Assert.Equal([false, false, false, true], read.Select(p => p.EndsStream));
    }

    [Fact]
    public void A_vorbis_stream_after_another_codecs_is_found_and_read_past_its_pages()
    {
        var opus = OggBuild.Stream(1, [OggBuild.OpusHead(), OggBuild.Packet(40, 1), OggBuild.Packet(40, 2)], breakAfter: new HashSet<int> { 0, 1 });
        var vorbis = OggBuild.Stream(2, [OggBuild.VorbisId(), OggBuild.Packet(50, 3), OggBuild.Packet(50, 4)], breakAfter: new HashSet<int> { 0, 1 });
        var file = OggBuild.File([opus[0], vorbis[0], opus[1], vorbis[1], opus[2], vorbis[2]]);
        var stream = Find(file);
        Assert.Equal(2u, stream.Serial);
        Assert.Equal([30, 50, 50], ReadAll(file, stream).Select(p => p.Packet.Length));
    }

    [Fact]
    public void Files_without_vorbis_name_their_first_codec()
    {
        Assert.Equal("Opus", Unsupported(OggBuild.File(OggBuild.Stream(1, [OggBuild.OpusHead()]))));
        Assert.Equal("Ogg", Unsupported(OggBuild.File(OggBuild.Stream(1, [OggBuild.Packet(20, 9)]))));
    }

    [Fact]
    public void A_signature_split_across_packets_names_no_codec()
    {
        // Another stream's BOS page holds a 1-byte packet then a 6-byte one: together "\x01vorbis", but not one packet.
        var fake = new TestPage(9, 0, TestPage.Bos, 0, [1, 6], [0x01, .. "vorbis"u8.ToArray()]);
        var vorbis = OggBuild.Vorbis(2, OggBuild.Packet(9, 0));
        var stream = Find(OggBuild.File([fake, vorbis[0], vorbis[1]]));
        Assert.Equal(2u, stream.Serial);
    }

    [Theory]
    [InlineData(new byte[] { 0x7F, (byte)'F', (byte)'L', (byte)'A', (byte)'C', 1 }, "Ogg FLAC")]
    [InlineData(new byte[] { 0x80, (byte)'t', (byte)'h', (byte)'e', (byte)'o', (byte)'r', (byte)'a' }, "Ogg Theora")]
    [InlineData(new byte[] { (byte)'S', (byte)'p', (byte)'e', (byte)'e', (byte)'x', 32, 32, 32 }, "Speex")]
    public void Other_codecs_are_named(byte[] first, string name)
    {
        var packet = new byte[first.Length + 10];
        first.CopyTo(packet, 0);
        Assert.Equal(name, Unsupported(OggBuild.File(OggBuild.Stream(1, [packet]))));
    }

    [Fact]
    public void Two_vorbis_streams_are_unsupported()
    {
        var a = OggBuild.Vorbis(1, OggBuild.Packet(9, 0));
        var b = OggBuild.Vorbis(2, OggBuild.Packet(9, 0));
        Assert.Equal("Ogg with several Vorbis streams", Unsupported(OggBuild.File([a[0], b[0], a[1], b[1]])));
    }

    [Theory]
    [InlineData(2u)]
    [InlineData(1u)]
    public void A_stream_beginning_after_the_vorbis_stream_ends_is_a_chain_whatever_its_serial(uint serial)
    {
        var file = OggBuild.File([.. OggBuild.Vorbis(1, OggBuild.Packet(9, 0)), .. OggBuild.Vorbis(serial, OggBuild.Packet(9, 0))]);
        Assert.Equal("Chained Ogg", Unsupported(file));
        var mixed = OggBuild.File([.. OggBuild.Vorbis(1, OggBuild.Packet(9, 0)), .. OggBuild.Stream(serial, [OggBuild.OpusHead()])]);
        Assert.Equal("Chained Ogg", Unsupported(mixed));
    }

    [Fact]
    public void A_multiplexed_stream_going_on_after_the_vorbis_stream_ends_is_no_chain()
    {
        var other = OggBuild.Stream(1, [OggBuild.OpusHead(), OggBuild.Packet(40, 1), OggBuild.Packet(40, 2)], breakAfter: new HashSet<int> { 0, 1 });
        var vorbis = OggBuild.Vorbis(2, OggBuild.Packet(9, 0));
        var stream = Find(OggBuild.File([other[0], vorbis[0], vorbis[1], other[1], other[2]]));
        Assert.True(stream.Ended);
    }

    [Fact]
    public void A_stream_beginning_inside_the_vorbis_stream_is_malformed()
    {
        var vorbis = FourPages();
        var late = OggBuild.Stream(2, [OggBuild.OpusHead()]);
        Malformed(OggBuild.File([vorbis[0], vorbis[1], late[0], vorbis[2], vorbis[3]]));
    }

    [Fact]
    public void A_page_of_no_stream_inside_the_vorbis_stream_is_malformed()
    {
        var vorbis = OggBuild.Vorbis(1, OggBuild.Packet(9, 0));
        var stray = OggBuild.Stream(9, [OggBuild.Packet(9, 0), OggBuild.Packet(9, 0)], breakAfter: new HashSet<int> { 0 });
        Malformed(OggBuild.File([vorbis[0], stray[1], vorbis[1]]));
    }

    private static List<TestPage> FourPages() =>
        OggBuild.Stream(1, [OggBuild.VorbisId(), OggBuild.Packet(9, 1), OggBuild.Packet(9, 2), OggBuild.Packet(9, 3)],
            breakAfter: new HashSet<int> { 0, 1, 2 });

    [Fact]
    public void A_missing_repeated_or_reordered_page_is_malformed_though_every_crc_holds()
    {
        var p = FourPages();
        var five = OggBuild.Stream(1, [OggBuild.VorbisId(), .. Enumerable.Range(1, 4).Select(i => OggBuild.Packet(9, (byte)i))],
            breakAfter: new HashSet<int> { 0, 1, 2, 3 });
        Malformed(OggBuild.File([five[0], five[1], five[3], five[4]]));
        Malformed(OggBuild.File([p[0], p[1], p[1], p[2], p[3]]));
        Malformed(OggBuild.File([p[0], p[2], p[1], p[3]]));
    }

    [Fact]
    public void A_damaged_page_with_the_stream_going_on_after_it_is_malformed()
    {
        var p = FourPages();
        Malformed(OggBuild.Concat([p[0].Bytes(), p[1].Bytes(badCrc: true), p[2].Bytes(), p[3].Bytes()]));
    }

    [Fact]
    public void Damage_inside_the_stream_is_malformed_whichever_streams_page_it_was()
    {
        // Damage can't be told to be another stream's, so inside the Vorbis stream it breaks it.
        var other = OggBuild.Stream(7, [OggBuild.OpusHead(), OggBuild.Packet(40, 1), OggBuild.Packet(40, 2)], breakAfter: new HashSet<int> { 0, 1 });
        var p = FourPages();
        Malformed(OggBuild.Concat([other[0].Bytes(), p[0].Bytes(), p[1].Bytes(), other[1].Bytes(badCrc: true), p[2].Bytes(), p[3].Bytes()]));
        Malformed(OggBuild.Concat([p[0].Bytes(), p[1].Bytes(), "garbage"u8.ToArray(), p[2].Bytes(), p[3].Bytes()]));
    }

    [Fact]
    public void Damage_after_the_stream_ends_is_passed_over()
    {
        var p = FourPages();
        var stream = Find(OggBuild.Concat([.. p.Select(x => x.Bytes()), "trailing junk OggS..."u8.ToArray()]));
        Assert.True(stream.Ended);
    }

    public static TheoryData<string> CheckFailures => ["continued", "granule-back", "granule-without-packet", "packet-without-granule", "eos-open"];

    private static TestPage Broken(TestPage page, string how) => how switch
    {
        "continued" => page with { Flags = (byte)(page.Flags | TestPage.Continued) },
        "granule-back" => page with { Granule = 0 },
        "granule-without-packet" => page with { Lacing = [255], Body = new byte[255], Granule = 9 },
        "packet-without-granule" => page with { Granule = -1 },
        "eos-open" => page with { Lacing = [255], Body = new byte[255], Granule = -1, Flags = TestPage.Eos },
        _ => throw new ArgumentOutOfRangeException(nameof(how)),
    };

    [Theory]
    [MemberData(nameof(CheckFailures))]
    public void A_page_failing_a_check_at_the_end_cuts_the_stream_short_there(string how)
    {
        var p = FourPages();
        var file = OggBuild.File([p[0], p[1], p[2], Broken(p[3], how)]);
        var stream = Find(file);
        Assert.False(stream.Ended);
        Assert.Equal(OggBuild.File([p[0], p[1], p[2]]).Length, stream.End.Value);
        Assert.Equal(3, ReadAll(file, stream).Count);
    }

    [Fact]
    public void A_page_numbered_out_of_turn_is_malformed_even_as_the_last()
    {
        var p = FourPages();
        Malformed(OggBuild.File([p[0], p[1], p[3]]));
        Malformed(OggBuild.File([p[0], p[1], p[2], p[2]]));
    }

    [Fact]
    public void A_vorbis_bos_page_failing_a_check_is_malformed()
    {
        var p = FourPages();
        Malformed(OggBuild.File([p[0] with { Sequence = 1 }, p[1], p[2], p[3]]));
        Malformed(OggBuild.File([p[0] with { Flags = TestPage.Bos | TestPage.Continued }, p[1], p[2], p[3]]));
        var opus = OggBuild.Stream(7, [OggBuild.OpusHead()]);
        Malformed(OggBuild.File([opus[0] with { Flags = TestPage.Bos }, p[0] with { Sequence = 3 }, p[1], p[2], p[3]]));
    }

    [Fact]
    public void A_lone_vorbis_bos_page_failing_a_check_is_malformed()
    {
        var id = OggBuild.VorbisId();
        var opus = OggBuild.Stream(7, [OggBuild.OpusHead()])[0] with { Flags = TestPage.Bos };
        foreach (var bad in new[]
                 {
                     new TestPage(1, 0, TestPage.Bos | TestPage.Eos | TestPage.Continued, 0, [30], id),
                     new TestPage(1, 1, TestPage.Bos | TestPage.Eos, 0, [30], id),
                 })
        {
            Malformed(OggBuild.File([bad]));
            Malformed(OggBuild.File([opus, bad]));
        }
    }

    [Fact]
    public void An_empty_eos_page_ends_the_stream_but_not_a_packet_left_open()
    {
        var p = FourPages();
        var closing = new TestPage(1, 4, TestPage.Eos, -1, [], []);
        Assert.True(Find(OggBuild.File([p[0], p[1], p[2], p[3] with { Flags = 0 }, closing])).Ended);

        var open = OggBuild.Stream(1, [OggBuild.VorbisId(), OggBuild.Packet(9, 1), OggBuild.Packet(600, 2)], segmentsPerPage: 2,
            breakAfter: new HashSet<int> { 0, 1 }, eos: false);
        var dangling = new TestPage(1, (uint)(open.Count - 1), (byte)(TestPage.Eos | TestPage.Continued), -1, [], []);
        var file = OggBuild.File([.. open.Take(open.Count - 1), dangling]);
        var stream = Find(file);
        Assert.False(stream.Ended);
        Assert.Equal([30, 9], ReadAll(file, stream).Select(r => r.Packet.Length));
    }

    [Theory]
    [MemberData(nameof(CheckFailures))]
    public void A_page_failing_a_check_with_the_stream_going_on_after_it_is_malformed(string how)
    {
        var p = FourPages();
        var broken = Broken(p[2], how) with { Flags = (byte)(Broken(p[2], how).Flags & ~TestPage.Eos) };
        if (how == "eos-open")
        {
            broken = Broken(p[2], how);
        }

        Malformed(OggBuild.File([p[0], p[1], broken, p[3]]));
    }

    [Fact]
    public void Damage_at_the_end_cuts_the_stream_short_there_and_its_open_packet_is_lost()
    {
        var pages = OggBuild.Stream(1, [OggBuild.VorbisId(), OggBuild.Packet(9, 1), OggBuild.Packet(600, 2)], segmentsPerPage: 2,
            breakAfter: new HashSet<int> { 0 });
        var good = pages.Take(pages.Count - 1).Select(p => p.Bytes()).ToArray();
        var file = OggBuild.Concat([.. good, pages[^1].Bytes(badCrc: true)]);
        var stream = Find(file);
        Assert.False(stream.Ended);
        Assert.Equal(good.Sum(g => g.Length), stream.End.Value);
        Assert.Equal([30, 9], ReadAll(file, stream).Select(p => p.Packet.Length));
    }

    [Fact]
    public void A_file_cut_inside_a_page_ends_the_stream_at_the_last_whole_page()
    {
        var p = FourPages();
        var whole = OggBuild.File(p);
        var cut = whole[..(whole.Length - 5)];
        var stream = Find(cut);
        Assert.False(stream.Ended);
        Assert.Equal(3, ReadAll(cut, stream).Count);
    }

    [Fact]
    public void A_wrong_continued_flag_is_malformed()
    {
        var p = FourPages();
        Malformed(OggBuild.File([p[0], p[1] with { Flags = TestPage.Continued }, p[2], p[3]]));
        var spanning = OggBuild.Stream(1, [OggBuild.VorbisId(), OggBuild.Packet(600, 1), OggBuild.Packet(9, 2), OggBuild.Packet(9, 3), OggBuild.Packet(9, 4)], segmentsPerPage: 2,
            breakAfter: new HashSet<int> { 0 });
        Malformed(OggBuild.File([spanning[0], spanning[1], spanning[2] with { Flags = (byte)(spanning[2].Flags & ~TestPage.Continued) },
            .. spanning.Skip(3)]));
    }

    [Fact]
    public void Granules_must_be_minus_one_where_no_packet_ends_and_never_go_back()
    {
        var spanning = OggBuild.Stream(1, [OggBuild.VorbisId(), OggBuild.Packet(600, 1)], segmentsPerPage: 2, breakAfter: new HashSet<int> { 0 });
        Malformed(OggBuild.File([spanning[0], spanning[1] with { Granule = 5 }, spanning[2]]));
        var p = FourPages();
        Malformed(OggBuild.File([p[0], p[1] with { Granule = 50 }, p[2], p[3]]));
    }

    [Fact]
    public void A_granule_below_minus_one_makes_a_page_damaged()
    {
        var p = FourPages();
        Malformed(OggBuild.File([p[0], p[1] with { Granule = -2 }, p[2], p[3]]));
        var stream = Find(OggBuild.File([p[0], p[1], p[2], p[3] with { Granule = -2 }]));
        Assert.False(stream.Ended);
    }

    [Fact]
    public void A_page_after_the_vorbis_streams_end_is_malformed()
    {
        var p = FourPages();
        var extra = p[3] with { Sequence = 4, Flags = 0 };
        Malformed(OggBuild.File([.. p, extra]));
    }

    [Fact]
    public void A_damaged_first_page_is_malformed()
    {
        var p = FourPages();
        Malformed(OggBuild.Concat([p[0].Bytes(badCrc: true), p[1].Bytes(), p[2].Bytes(), p[3].Bytes()]));
    }

    [Fact]
    public void Pages_of_another_version_with_reserved_flags_or_cut_inside_their_lacing_are_damage()
    {
        // Each with its CRC right, so only the check meant can refuse it.
        var p = FourPages();
        var whole = OggBuild.File([p[0], p[1], p[2]]);
        var spread = p[3] with { Lacing = [4, 5], Body = new byte[9] };
        foreach (var bad in new[]
                 {
                     (p[3] with { Version = 1 }).Bytes(), (p[3] with { Flags = (byte)(p[3].Flags | 8) }).Bytes(),
                     spread.Bytes()[..28],
                 })
        {
            var stream = Find(OggBuild.Concat([whole, bad]));
            Assert.False(stream.Ended);
            Assert.Equal(whole.Length, stream.End.Value);
        }

        Assert.True(Find(OggBuild.Concat([whole, spread.Bytes()])).Ended);
    }

    [Fact]
    public void Empty_pages_between_a_packets_pieces_are_read_through()
    {
        var pages = OggBuild.Stream(1, [OggBuild.VorbisId(), OggBuild.Packet(600, 1)], segmentsPerPage: 2, breakAfter: new HashSet<int> { 0 });
        // Between the packet's two pieces, a page with no segments: it continues nothing and ends nothing.
        var empty = new TestPage(1, 2, TestPage.Continued, -1, [], []);
        var renumbered = pages.Select((page, i) => i >= 2 ? page with { Sequence = page.Sequence + 1 } : page).ToList();
        renumbered.Insert(2, empty);
        var file = OggBuild.File(renumbered);
        var read = ReadAll(file, Find(file));
        Assert.Equal(OggBuild.Packet(600, 1), read[1].Bytes);
    }

    [Fact]
    public void Header_sized_packets_spanning_many_pages_are_read_whole_with_their_granules()
    {
        var comment = OggBuild.Packet(2000, 3, "vorbis"u8);
        var setup = OggBuild.Packet(3000, 5, "vorbis"u8);
        var pages = OggBuild.Stream(1, [OggBuild.VorbisId(), comment, setup, OggBuild.Packet(20, 0)], segmentsPerPage: 3,
            breakAfter: new HashSet<int> { 0, 2 }, granuleOf: i => i <= 2 ? 0 : 128);
        Assert.True(pages.Count > 8);
        var file = OggBuild.File(pages);
        var read = ReadAll(file, Find(file));
        Assert.Equal(comment, read[1].Bytes);
        Assert.Equal(setup, read[2].Bytes);
        Assert.Equal(0, read[1].Packet.PageGranule!.Value.Value);
        Assert.Equal(0, read[2].Packet.PageGranule!.Value.Value);
        Assert.Equal(128, read[3].Packet.PageGranule!.Value.Value);
    }

    [Fact]
    public void Moving_to_a_start_another_streams_reader_gave_or_a_default_one_is_refused()
    {
        var pages = OggBuild.Stream(1, [OggBuild.VorbisId(), OggBuild.Packet(600, 1), OggBuild.Packet(9, 2)], breakAfter: new HashSet<int> { 0 });
        var file = OggBuild.File(pages);
        var stream = Find(file);
        var starts = ReadAll(file, stream).Select(r => r.Packet.Start).ToList();
        var other = new OggPackets(file, Find(file), CancellationToken.None);
        Assert.Throws<ArgumentOutOfRangeException>(() => other.MoveTo(starts[2]));
        Assert.Throws<ArgumentOutOfRangeException>(() => other.MoveTo(default));

        var reader = new OggPackets(file, stream, CancellationToken.None);
        reader.MoveTo(starts[2]);
        Assert.True(reader.TryNext(new byte[16], out var packet));
        Assert.Equal(9, packet.Length);
        reader.MoveTo(starts[1]);
        Assert.True(reader.TryNext(new byte[16], out packet));
        Assert.Equal(600, packet.Length);
    }

    /// <summary>After the stream, damage made of near-pages: every 300 bytes a header claiming a 65 KB page, so each
    /// costs a CRC over 65 KB before it fails.</summary>
    private static byte[] CostlyDamage(int bytes)
    {
        var header = new TestPage(9, 0, 0, 0, Enumerable.Repeat((byte)255, 255).ToArray(), []).Bytes()[..(27 + 255)];
        var damage = new byte[bytes + 70_000];
        for (var at = 0; at + header.Length <= bytes; at += 300)
        {
            header.CopyTo(damage, at);
        }

        return damage;
    }

    // Discovery's loops check cancellation every 256 pages (or places tried), never before the first: with a cancelled
    // token, 255 finish and the 256th is cancelled.
    private static readonly CancellationToken Cancelled = new(canceled: true);

    [Theory]
    [InlineData(256, false)]
    [InlineData(257, true)]
    public void Reading_the_opening_group_checks_cancellation_every_256_pages(int streams, bool cancels)
    {
        // No Vorbis stream in it, so finding stops after the group.
        var file = OggBuild.File(Enumerable.Range(10, streams).Select(i => new TestPage((uint)i, 0, TestPage.Bos, -1, [], [])));
        if (cancels)
        {
            Assert.ThrowsAny<OperationCanceledException>(() => OggStream.FindVorbis(file, new SourceBudget(long.MaxValue), Cancelled));
        }
        else
        {
            Assert.Equal("Ogg", Assert.Throws<AudioUnsupportedException>(() => OggStream.FindVorbis(file, new SourceBudget(long.MaxValue), Cancelled)).Format);
        }
    }

    [Theory]
    [InlineData(255, false)]
    [InlineData(256, true)]
    public void Checking_the_streams_pages_checks_cancellation_every_256_pages(int pages, bool cancels)
    {
        var packets = Enumerable.Range(1, pages - 1).Select(i => OggBuild.Packet(9, (byte)i));
        var file = OggBuild.File(OggBuild.Stream(1, [OggBuild.VorbisId(), .. packets], breakAfter: Enumerable.Range(0, pages).ToHashSet()));
        if (cancels)
        {
            Assert.ThrowsAny<OperationCanceledException>(() => OggStream.FindVorbis(file, new SourceBudget(long.MaxValue), Cancelled));
        }
        else
        {
            Assert.True(OggStream.FindVorbis(file, new SourceBudget(long.MaxValue), Cancelled).Ended);
        }
    }

    [Theory]
    [InlineData(255, false)]
    [InlineData(256, true)]
    public void Scanning_damage_checks_cancellation_every_256_places_tried(int places, bool cancels)
    {
        var p = FourPages();
        var fake = p[1].Bytes(badCrc: true);
        var file = OggBuild.Concat([OggBuild.File(p), .. Enumerable.Repeat(fake, places)]);
        if (cancels)
        {
            Assert.ThrowsAny<OperationCanceledException>(() => OggStream.FindVorbis(file, new SourceBudget(long.MaxValue), Cancelled));
        }
        else
        {
            Assert.True(OggStream.FindVorbis(file, new SourceBudget(long.MaxValue), Cancelled).Ended);
        }
    }

    [Fact]
    public async Task Opens_cancelled_while_they_run_free_their_turns_for_the_next()
    {
        var opener = new AudioOpener(AudioOpenLimits.Default);
        var slow = OggBuild.Concat([OggBuild.File(FourPages()), CostlyDamage(4_000_000)]);
        for (var i = 0; i < 3; i++)
        {
            using var source = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opener.OpenAsync(slow, source.Token));
        }

        var next = opener.OpenAsync(File.ReadAllBytes(OggBuild.FixturePath("sine-stereo-44k.ogg")));
        Assert.Same(next, await Task.WhenAny(next, Task.Delay(TimeSpan.FromSeconds(10))));
        Assert.IsType<AudioOpen.Opened>(await next);
    }

    [Fact]
    public void Finding_a_stream_can_be_cancelled()
    {
        var packets = Enumerable.Range(0, 2000).Select(i => OggBuild.Packet(3, (byte)i)).ToArray();
        var file = OggBuild.File(OggBuild.Stream(1, [OggBuild.VorbisId(), .. packets], segmentsPerPage: 1));
        Assert.ThrowsAny<OperationCanceledException>(() => OggStream.FindVorbis(file, new SourceBudget(long.MaxValue), new CancellationToken(canceled: true)));
    }

    [Fact]
    public void The_opener_plays_vorbis_after_another_codec_and_says_why_other_ogg_files_dont_play()
    {
        var opus = OggBuild.Stream(1, [OggBuild.OpusHead(), OggBuild.Packet(40, 1)], breakAfter: new HashSet<int> { 0 });
        var setup = VorbisBuild.Minimal();
        var vorbis = OggBuild.Stream(2, [VorbisBuild.Id(), VorbisBuild.Comment(), setup.Packet(), [0], [0], [0]],
            breakAfter: new HashSet<int> { 0, 2 }, granuleOf: i => i <= 3 ? 0 : (i - 3) * 128);
        var open = AudioOpener.Open(OggBuild.File([opus[0], vorbis[0], opus[1], .. vorbis[1..]]), AudioOpenLimits.Default, CancellationToken.None);
        var source = Assert.IsType<AudioOpen.Opened>(open).Source;
        Assert.Equal(AudioFormat.Vorbis, source.Format);
        Assert.Equal(256, source.Frames);

        var opusOnly = AudioOpener.Open(OggBuild.File(OggBuild.Stream(1, [OggBuild.OpusHead()])), AudioOpenLimits.Default, CancellationToken.None);
        Assert.Equal("Opus", Assert.IsType<AudioOpen.Unsupported>(opusOnly).Format);

        var p = FourPages();
        var damaged = AudioOpener.Open(OggBuild.File([p[0], p[2], p[3]]), AudioOpenLimits.Default, CancellationToken.None);
        Assert.IsType<AudioOpen.Malformed>(damaged);
    }
}
