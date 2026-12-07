using ZGF.Audio.Decoding;
using ZGF.Audio.Decoding.Ogg;
using ZGF.Audio.Decoding.Vorbis;

namespace ZGF.Audio.Tests;

public class VorbisSetupTests
{
    private static VorbisSetup Read(byte[] file, AudioOpenLimits? limits = null, CancellationToken ct = default)
    {
        limits ??= AudioOpenLimits.Default;
        var budget = new SourceBudget(limits.MostSourceBytes);
        var stream = OggStream.FindVorbis(file, budget, ct);
        return VorbisSetup.Read(file, stream, limits, budget, ct);
    }

    private static void Malformed(byte[] file) => Assert.Throws<AudioFormatException>(() => Read(file));

    private static void Malformed(TestSetup setup) => Malformed(VorbisBuild.File(setup));

    private static AudioLimit TooLarge(byte[] file, AudioOpenLimits? limits = null) =>
        Assert.Throws<AudioLimitException>(() => Read(file, limits)).Limit;

    /// <summary>A codebook read alone from <paramref name="bits"/>.</summary>
    private static Codebook Book(TestBook book, long budget = long.MaxValue)
    {
        var w = new BitWriter();
        book.WriteTo(w);
        var bytes = w.ToArray();
        var reader = new BitReader(bytes);
        return Codebook.Read(ref reader, new SourceBudget(budget), CancellationToken.None);
    }

    private static int[] DecodeAll(Codebook book, BitWriter bits, int count)
    {
        var bytes = bits.ToArray();
        var reader = new BitReader(bytes);
        var entries = new int[count];
        for (var i = 0; i < count; i++)
        {
            Assert.True(book.TryDecode(ref reader, out entries[i]));
        }

        return entries;
    }

    [Fact]
    public void A_real_encoders_setup_reads()
    {
        var setup = Read(File.ReadAllBytes(OggBuild.FixturePath("sine-stereo-44k.ogg")));
        Assert.Equal(2, setup.Channels);
        Assert.Equal(44100, setup.Rate.Hertz);
        Assert.Equal(256, setup.ShortBlock);
        Assert.Equal(2048, setup.LongBlock);
        Assert.NotEmpty(setup.Codebooks);
        Assert.Equal(2, setup.Modes.Count);
        Assert.True(setup.Bytes > 0);
    }

    [Fact]
    public void A_minimal_setup_reads()
    {
        var setup = Read(VorbisBuild.File(VorbisBuild.Minimal()));
        Assert.Single(setup.Codebooks);
        Assert.Equal([0, 256], setup.Floors[0].Xs);
        Assert.Equal(256, setup.Floors[0].Range);
    }

    [Fact]
    public void The_bit_reader_reads_least_significant_first_and_stays_ended()
    {
        var bytes = new byte[] { 0b1011_0110, 0xFF };
        var reader = new BitReader(bytes);
        Assert.True(reader.TryRead(0, out var zero));
        Assert.Equal(0u, zero);
        Assert.True(reader.TryRead(3, out var three));
        Assert.Equal(0b110u, three);
        Assert.True(reader.TryRead(9, out var nine));
        Assert.Equal(0b1_1111_0110u >> 0 & 0x1FF, nine & 0x1FF);
        Assert.Equal(4, reader.BitsLeft);
        Assert.False(reader.TryRead(5, out _));
        Assert.True(reader.Ended);
        Assert.False(reader.TryRead(0, out _));
        Assert.False(reader.TryRead(1, out _));
        Assert.Equal(0, reader.BitsLeft);
    }

    [Fact]
    public void Codewords_are_assigned_in_order_and_decode_short_and_long()
    {
        // Lengths 1..11 then two of 12: complete, and longer than the fast table.
        int[] lengths = [.. Enumerable.Range(1, 11), 12, 12];
        var book = Book(new TestBook(1, lengths));
        var w = new BitWriter();
        int[] order = [0, 3, 12, 11, 10, 1, 7];
        foreach (var e in order)
        {
            // Entry e (< 11) is e ones then a zero; the two 12-bit ones are eleven ones then 0 or 1.
            var length = lengths[e];
            var code = e < 11 ? ((1u << e) - 1) << 1 : e == 11 ? 0xFFEu : 0xFFFu;
            w.Code(code, length);
        }

        Assert.Equal(order, DecodeAll(book, w, order.Length));
    }

    [Fact]
    public void An_ordered_book_reads_its_runs()
    {
        var book = Book(new TestBook(1, [2, 2, 2, 3, 3]) { Ordered = true });
        var w = new BitWriter().Code(0b00, 2).Code(0b110, 3).Code(0b10, 2).Code(0b111, 3).Code(0b01, 2);
        Assert.Equal([0, 3, 2, 4, 1], DecodeAll(book, w, 5));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void A_single_entry_book_reads_one_bit_whichever_it_is(int bit)
    {
        var book = Book(new TestBook(1, [0, 0, 1, 0]));
        var bytes = new BitWriter().Write((uint)bit, 1).Write((uint)bit, 1).ToArray();
        var reader = new BitReader(bytes);
        Assert.True(book.TryDecode(ref reader, out var entry));
        Assert.Equal(2, entry);
        Assert.Equal(bytes.Length * 8 - 1, reader.BitsLeft);
    }

    [Fact]
    public void A_single_entry_book_at_the_packets_end_ends_it()
    {
        var book = Book(new TestBook(1, [1]));
        var reader = new BitReader([]);
        Assert.False(book.TryDecode(ref reader, out _));
        Assert.True(reader.Ended);
    }

    [Fact]
    public void Bad_huffman_codes_are_malformed()
    {
        Assert.Throws<AudioFormatException>(() => Book(new TestBook(1, [1, 1, 1])));
        Assert.Throws<AudioFormatException>(() => Book(new TestBook(1, [1, 2])));
        Assert.Throws<AudioFormatException>(() => Book(new TestBook(1, [2])));
        Assert.Throws<AudioFormatException>(() => Book(new TestBook(1, [0, 2, 0])));
    }

    [Fact]
    public void An_ordered_run_past_the_entries_is_malformed()
    {
        var book = new TestBook(1, [1, 1])
        {
            Raw = w => w.Write(0x564342, 24).Write(1, 16).Write(2, 24).Flag(true).Write(0, 5).Write(3, 2),
        };
        Assert.Throws<AudioFormatException>(() => Book(book));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(100)]
    public void A_book_with_no_entry_used_reads_and_decoding_from_it_fails_reading_nothing(int entries)
    {
        // libvorbis takes such a book; it has no codes at all, and vorbis_book_decode fails without reading: the
        // packet reads on from where it was (the synthetic-empty-books fixture checks the decode against libvorbis).
        var book = Book(new TestBook(1, new int[entries]));
        Assert.True(book.IsEmpty);
        var bytes = new byte[] { 0xA5, 0x00 };
        var reader = new BitReader(bytes);
        Assert.False(book.TryDecode(ref reader, out _));
        Assert.False(reader.Ended);
        Assert.True(reader.TryRead(8, out var next));
        Assert.Equal(0xA5u, next);
    }

    [Fact]
    public void A_complete_code_down_to_32_bits_decodes_every_entry()
    {
        // Lengths 1 to 31, then two of 32: entry k (k < 31) is k ones then a zero; the last two are 31 ones then 0 or 1.
        int[] lengths = [.. Enumerable.Range(1, 31), 32, 32];
        var book = Book(new TestBook(1, lengths));
        var bits = new BitWriter();
        for (var k = 0; k < lengths.Length; k++)
        {
            var length = lengths[k];
            var code = k < 31 ? (uint)((1UL << length) - 2) : (uint)(0xFFFFFFFEu + (k - 31));
            bits.Code(code, length);
        }

        Assert.Equal(Enumerable.Range(0, lengths.Length), DecodeAll(book, bits, lengths.Length));
    }

    [Fact]
    public void A_32_bit_field_reads_from_any_bit()
    {
        for (var offset = 0; offset < 8; offset++)
        {
            var bytes = new BitWriter().Write(0, offset).Write(0xDEADBEEF, 32).Write(1, 1).ToArray();
            var reader = new BitReader(bytes);
            Assert.True(reader.TryRead(offset, out _));
            Assert.True(reader.TryRead(32, out var value));
            Assert.Equal(0xDEADBEEFu, value);
            Assert.True(reader.TryReadFlag(out var flag));
            Assert.True(flag);
        }
    }

    [Fact]
    public void Lookup_type_1_builds_each_vector_from_the_entry_number()
    {
        var book = Book(new TestBook(2, [2, 2, 2, 2]) { Lookup = 1, Multiplicands = [0, 1] });
        Assert.Equal([0f, 0f], book.ValuesOf(0).ToArray());
        Assert.Equal([1f, 0f], book.ValuesOf(1).ToArray());
        Assert.Equal([0f, 1f], book.ValuesOf(2).ToArray());
        Assert.Equal([1f, 1f], book.ValuesOf(3).ToArray());
    }

    [Fact]
    public void Lookup_type_2_reads_each_value_and_sequences_add_up()
    {
        var book = Book(new TestBook(2, [1, 1]) { Lookup = 2, ValueBits = 3, Sequenced = true, Multiplicands = [1, 2, 3, 4] });
        Assert.Equal([1f, 3f], book.ValuesOf(0).ToArray());
        Assert.Equal([3f, 7f], book.ValuesOf(1).ToArray());
    }

    [Fact]
    public void Minimum_and_delta_scale_the_values()
    {
        var book = Book(new TestBook(1, [1, 1])
        {
            Lookup = 2, ValueBits = 2, Multiplicands = [1, 3], Minimum = VorbisBuild.Float(-1, 0), Delta = VorbisBuild.Float(1, -1),
        });
        Assert.Equal([-0.5f], book.ValuesOf(0).ToArray());
        Assert.Equal([0.5f], book.ValuesOf(1).ToArray());
    }

    [Fact]
    public void Lookup_type_3_is_malformed()
    {
        Assert.Throws<AudioFormatException>(() => Book(new TestBook(1, [1, 1]) { Lookup = 3 }));
    }

    [Theory]
    [InlineData(16, 2, 4)]
    [InlineData(17, 2, 4)]
    [InlineData(15, 2, 3)]
    [InlineData(1000, 3, 10)]
    [InlineData(999, 3, 9)]
    [InlineData(1, 5, 1)]
    [InlineData(3, 65535, 1)]
    [InlineData(16777215, 1, 16777215)]
    public void Lookup1_values_is_the_greatest_root(int entries, int dimensions, long expected)
    {
        Assert.Equal(expected, Codebook.Lookup1Values(entries, dimensions));
    }

    [Fact]
    public void Floats_unpack_as_vorbis_packs_them()
    {
        Assert.Equal(1f, Codebook.Float32(VorbisBuild.Float(1, 0)));
        Assert.Equal(-3f, Codebook.Float32(VorbisBuild.Float(-3, 0)));
        Assert.Equal(0.25f, Codebook.Float32(VorbisBuild.Float(1, -2)));
        Assert.Equal(0f, Codebook.Float32(0));
    }

    private static TestSetup WithResidueBooks(TestBook classbook, TestBook stage)
    {
        var minimal = VorbisBuild.Minimal();
        return minimal with
        {
            Books = [minimal.Books[0], classbook, stage],
            Residues = [new TestResidue(1, 0, 64, 8, 1, [[2, -1, -1, -1, -1, -1, -1, -1], [-1, -1, -1, -1, -1, -1, -1, -1]])],
        };
    }

    [Fact]
    public void A_classbook_needs_no_lookup_but_a_stage_book_does()
    {
        var scalar = new TestBook(1, [1, 1]);
        var vector = new TestBook(2, [1, 1]) { Lookup = 2, Multiplicands = [0, 1, 1, 0] };
        Read(VorbisBuild.File(WithResidueBooks(scalar, vector)));
        Malformed(WithResidueBooks(scalar, scalar));
    }

    [Fact]
    public void A_classbook_too_small_for_its_classifications_is_malformed()
    {
        var scalar = new TestBook(2, [1, 1]);
        var vector = new TestBook(2, [1, 1]) { Lookup = 2, Multiplicands = [0, 1, 1, 0] };
        Malformed(WithResidueBooks(scalar, vector));
    }

    [Fact]
    public void Residue_faults_are_malformed()
    {
        var minimal = VorbisBuild.Minimal();
        Malformed(minimal with { Residues = [new TestResidue(0, 10, 5, 1, 0, [[-1, -1, -1, -1, -1, -1, -1, -1]])] });
        Malformed(minimal with { Residues = [new TestResidue(0, 0, 0, 1, 7, [[-1, -1, -1, -1, -1, -1, -1, -1]])] });
        Malformed(minimal with { Residues = [new TestResidue(0, 0, 0, 1, 0, [[9, -1, -1, -1, -1, -1, -1, -1]])] });
        Malformed(minimal with { Residues = [new TestResidue(3, 0, 0, 1, 0, [[-1, -1, -1, -1, -1, -1, -1, -1]])] });
    }

    [Fact]
    public void Floor_faults_are_malformed_and_floor_0_unsupported()
    {
        var minimal = VorbisBuild.Minimal();
        Malformed(minimal with { Floors = [new TestFloor([0], [(2, 0, -1, [-1])], 1, 8, [5, 5])] });
        Malformed(minimal with { Floors = [new TestFloor([0], [(1, 0, -1, [-1])], 1, 8, [0])] });
        Malformed(minimal with { Floors = [new TestFloor([0], [(1, 1, 9, [-1, -1])], 1, 8, [3])] });
        Malformed(minimal with { Floors = [new TestFloor([0], [(1, 0, -1, [9])], 1, 8, [3])] });
        Malformed(minimal with { Floors = [new TestFloor([], [], 1, 8, []) { Type = 2 }] });
        var sixtySix = Enumerable.Range(0, 16).Select(_ => 0).ToArray();
        var xs = Enumerable.Range(2, 64).ToArray();
        Malformed(minimal with { Floors = [new TestFloor(sixtySix, [(4, 0, -1, [-1])], 1, 8, xs)] });
        var floor0 = minimal with { Floors = [new TestFloor([], [], 1, 8, []) { Type = 0 }] };
        Assert.Equal("Vorbis floor 0", Assert.Throws<AudioUnsupportedException>(() => Read(VorbisBuild.File(floor0))).Format);
    }

    [Fact]
    public void A_floor_of_exactly_65_values_reads()
    {
        var minimal = VorbisBuild.Minimal();
        var classes = Enumerable.Range(0, 21).Select(_ => 0).ToArray();
        var xs = Enumerable.Range(2, 63).ToArray();
        Read(VorbisBuild.File(minimal with { Floors = [new TestFloor(classes, [(3, 0, -1, [-1])], 1, 8, xs)] }));
    }

    [Fact]
    public void Mapping_faults_are_malformed()
    {
        var two = VorbisBuild.Minimal(channels: 2);
        Malformed(two with { Mappings = [new TestMapping([(1, 1)], [0, 0], [(0, 0)])] });
        Malformed(two with { Mappings = [new TestMapping([], [0, 0], [(0, 0)]) { Reserved = 1 }] });
        Malformed(two with { Mappings = [new TestMapping([], [0, 2], [(0, 0), (0, 0)])] });
        Malformed(two with { Mappings = [new TestMapping([], [0, 0], [(1, 0)])] });
        Malformed(two with { Mappings = [new TestMapping([], [0, 0], [(0, 1)])] });
        Read(VorbisBuild.File(two with { Mappings = [new TestMapping([(0, 1)], [0, 1], [(0, 0), (0, 0)])] }));
    }

    [Fact]
    public void Mode_and_framing_faults_are_malformed()
    {
        var minimal = VorbisBuild.Minimal();
        Malformed(minimal with { WindowType = 1 });
        Malformed(minimal with { Modes = [(false, 1)] });
        Malformed(minimal with { Framing = false });
    }

    [Fact]
    public void Identification_faults_are_malformed_or_past_a_limit()
    {
        var setup = VorbisBuild.Minimal().Packet();
        Malformed(VorbisBuild.File(VorbisBuild.Id(channels: 0), setup));
        Malformed(VorbisBuild.File(VorbisBuild.Id(rate: 0), setup));
        Malformed(VorbisBuild.File(VorbisBuild.Id(shortExponent: 5), setup));
        Malformed(VorbisBuild.File(VorbisBuild.Id(longExponent: 14), setup));
        Malformed(VorbisBuild.File(VorbisBuild.Id(shortExponent: 11, longExponent: 8), setup));
        var versioned = VorbisBuild.Id();
        versioned[7] = 1;
        Malformed(VorbisBuild.File(versioned, setup));
        var unframed = VorbisBuild.Id();
        unframed[29] = 0;
        Malformed(VorbisBuild.File(unframed, setup));
        Assert.Equal(AudioLimit.Channels, TooLarge(VorbisBuild.File(VorbisBuild.Id(channels: 9), setup)));
        Assert.Equal(AudioLimit.SampleRate, TooLarge(VorbisBuild.File(VorbisBuild.Id(rate: 7999), setup)));
        Assert.Equal(AudioLimit.SampleRate, TooLarge(VorbisBuild.File(VorbisBuild.Id(rate: 192_001), setup)));
    }

    [Fact]
    public void Headers_out_of_place_are_malformed()
    {
        var id = VorbisBuild.Id();
        var setup = VorbisBuild.Minimal().Packet();
        byte[] audio = [0];

        // The identification header sharing its page.
        Malformed(OggBuild.File(OggBuild.Stream(1, [id, VorbisBuild.Comment(), setup, audio], breakAfter: new HashSet<int> { 2 },
            granuleOf: i => i <= 2 ? 0 : 64)));

        // The setup header not ending its page: audio shares it.
        Malformed(OggBuild.File(OggBuild.Stream(1, [id, VorbisBuild.Comment(), setup, audio], breakAfter: new HashSet<int> { 0 },
            granuleOf: _ => 0)));

        // A header page with a granule other than 0.
        Malformed(OggBuild.File(OggBuild.Stream(1, [id, VorbisBuild.Comment(), setup, audio], breakAfter: new HashSet<int> { 0, 2 },
            granuleOf: i => i == 2 ? 5 : 0)));

        // No audio.
        Malformed(OggBuild.File(OggBuild.Stream(1, [id, VorbisBuild.Comment(), setup], breakAfter: new HashSet<int> { 0 },
            granuleOf: _ => 0)));

        // The comment header missing.
        Malformed(OggBuild.File(OggBuild.Stream(1, [id, setup, audio], breakAfter: new HashSet<int> { 0, 1 }, granuleOf: _ => 0)));
    }

    /// <summary>The headers each on pages of their own, laid out by <paramref name="segmentsPerPage"/>.</summary>
    private static byte[] Laid(byte[] comment, byte[] setup, int segmentsPerPage = 255) =>
        OggBuild.File(OggBuild.Stream(1, [VorbisBuild.Id(), comment, setup, [0]], segmentsPerPage,
            breakAfter: new HashSet<int> { 0, 1, 2 }, granuleOf: i => i <= 2 ? 0 : 64));

    private static byte[] CommentOf(Action<BitWriter> fields) =>
        new BitWriter().Bytes("\x03vorbis"u8).Also(fields).ToArray();

    [Fact]
    public void Comment_fields_are_walked_by_their_lengths()
    {
        var setup = VorbisBuild.Minimal().Packet();
        Read(Laid(CommentOf(w => w.Write(3, 32).Bytes("abc"u8).Write(2, 32).Write(1, 32).Bytes("x"u8).Write(0, 32).Flag(true)), setup));

        // Only the signature.
        Malformed(Laid(CommentOf(_ => { }), setup));
        // A vendor string longer than the packet.
        Malformed(Laid(CommentOf(w => w.Write(1000, 32).Bytes("abc"u8).Write(0, 32).Flag(true)), setup));
        // A comment longer than the packet.
        Malformed(Laid(CommentOf(w => w.Write(0, 32).Write(1, 32).Write(500, 32).Bytes("abc"u8).Flag(true)), setup));
        // More comments than there are.
        Malformed(Laid(CommentOf(w => w.Write(0, 32).Write(3, 32).Write(0, 32).Flag(true)), setup));
        // No framing byte.
        Malformed(Laid(CommentOf(w => w.Write(0, 32).Write(0, 32)), setup));
        // The framing bit cleared.
        Malformed(Laid(CommentOf(w => w.Write(0, 32).Write(0, 32).Write(0xFE, 8)), setup));
    }

    /// <summary>A comment header with a vendor string of <paramref name="vendor"/> zero bytes and no comments.</summary>
    private static byte[] VendorComment(int vendor)
    {
        var comment = new byte[7 + 4 + vendor + 4 + 1];
        "\x03vorbis"u8.CopyTo(comment);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(comment.AsSpan(7), (uint)vendor);
        comment[^1] = 1;
        return comment;
    }

    [Fact]
    public void A_comment_field_split_across_pages_reads_and_cut_inside_is_malformed()
    {
        // A 242-byte vendor puts the comment count at bytes 253 to 256: across the first page's end, one segment a page.
        var setup = VorbisBuild.Minimal().Packet();
        var comment = VendorComment(242);
        Read(Laid(comment, setup, segmentsPerPage: 1));
        Malformed(Laid(comment[..255], setup, segmentsPerPage: 1));
    }

    [Fact]
    public void An_identification_header_not_of_30_bytes_is_malformed()
    {
        var setup = VorbisBuild.Minimal().Packet();
        byte[] padded = [.. VorbisBuild.Id(), .. new byte[270]];

        // Split over two pages: the first ending inside it, the second ending it at granule 0.
        Malformed(OggBuild.File(OggBuild.Stream(1, [padded, VorbisBuild.Comment(), setup, [0]], breakAfter: new HashSet<int> { 0, 2 },
            granuleOf: i => i <= 2 ? 0 : 64, segmentsPerPage: 1)));
        Malformed(VorbisBuild.File([.. VorbisBuild.Id(), 0], setup));
        Malformed(VorbisBuild.File(VorbisBuild.Id()[..29], setup));
    }

    // Each long loop checks cancellation before an item past each whole 64Ki done, never before the first: so with a
    // cancelled token, one block of work finishes and one item more is cancelled, wherever the loop sits.
    private static readonly CancellationToken Cancelled = new(canceled: true);

    private static void CancelledAfterABlock(bool cancels, Action work)
    {
        if (cancels)
        {
            Assert.ThrowsAny<OperationCanceledException>(work);
        }
        else
        {
            work();
        }
    }

    [Theory]
    [InlineData(65536, false, false)]
    [InlineData(65537, false, true)]
    [InlineData(65536, true, false)]
    [InlineData(65537, true, true)]
    public void Reading_lengths_checks_cancellation_after_each_64Ki_entries(int entries, bool sparse, bool cancels)
    {
        var lengths = Enumerable.Repeat(17, entries).ToArray();
        lengths[0] = sparse ? 0 : 17;
        var w = new BitWriter();
        new TestBook(1, lengths).WriteTo(w);

        // Past the sync pattern, dimensions and entries: 64 bits.
        var bytes = w.ToArray()[8..];
        CancelledAfterABlock(cancels, () =>
        {
            var reader = new BitReader(bytes);
            Codebook.ReadLengths(ref reader, new byte[entries], Cancelled);
        });
    }

    public static TheoryData<int[], bool> OrderedRuns => new()
    {
        { [65536], false },
        // The block's end inside the second run, and between the runs.
        { [65535, 2], true },
        { [65536, 1], true },
        { [1000, 64536], false },
    };

    [Theory]
    [MemberData(nameof(OrderedRuns))]
    public void Reading_ordered_lengths_checks_cancellation_after_each_64Ki_entries(int[] runs, bool cancels)
    {
        var lengths = runs.SelectMany((count, run) => Enumerable.Repeat(16 + run, count)).ToArray();
        var w = new BitWriter();
        new TestBook(1, lengths) { Ordered = true }.WriteTo(w);
        var bytes = w.ToArray()[8..];
        CancelledAfterABlock(cancels, () =>
        {
            var reader = new BitReader(bytes);
            Codebook.ReadLengths(ref reader, new byte[lengths.Length], Cancelled);
        });
    }

    [Theory]
    [InlineData(65536, false)]
    [InlineData(65537, true)]
    public void Assigning_and_building_codes_check_cancellation_after_each_64Ki_entries(int entries, bool cancels)
    {
        // A complete code: all 16 bits, or one 16-bit codeword split into two of 17.
        byte[] lengths = entries == 65536
            ? Enumerable.Repeat((byte)16, entries).ToArray()
            : [.. Enumerable.Repeat((byte)16, entries - 2), 17, 17];
        var codes = new uint[entries];
        Codebook.Assign(lengths, entries, codes, CancellationToken.None);
        CancelledAfterABlock(cancels, () => Codebook.Assign(lengths, entries, new uint[entries], Cancelled));
        CancelledAfterABlock(cancels, () =>
            Codebook.Build(lengths, codes, entries, new int[(entries - 1) * 2], new int[1024], Cancelled));
    }

    [Theory]
    [InlineData(1, 32768, false)]
    [InlineData(1, 32769, true)]
    [InlineData(2, 32768, false)]
    [InlineData(2, 32769, true)]
    public void Unpacking_vectors_checks_cancellation_after_each_64Ki_values(int lookup, int dimensions, bool cancels)
    {
        // Two entries of a code of one bit each: only the lookup is long enough to check.
        var book = new TestBook(dimensions, [1, 1])
        {
            Lookup = lookup, Multiplicands = lookup == 1 ? [1] : new uint[2 * dimensions],
        };
        var w = new BitWriter();
        book.WriteTo(w);
        var bytes = w.ToArray();
        CancelledAfterABlock(cancels, () =>
        {
            var reader = new BitReader(bytes);
            Codebook.Read(ref reader, new SourceBudget(long.MaxValue), Cancelled);
        });
    }

    [Theory]
    [InlineData(65536, false)]
    [InlineData(65537, true)]
    public void Reading_multiplicands_checks_cancellation_after_each_64Ki(int count, bool cancels)
    {
        var bytes = new byte[(count + 7) / 8];
        CancelledAfterABlock(cancels, () =>
        {
            var reader = new BitReader(bytes);
            Codebook.ReadMultiplicands(ref reader, count, 1, new SourceBudget(long.MaxValue), Cancelled);
        });
    }

    [Theory]
    [InlineData(65536, false)]
    [InlineData(65537, true)]
    public void Walking_comments_checks_cancellation_after_each_64Ki(int comments, bool cancels)
    {
        // Empty comments, then the framing bit cleared: malformed when the walk isn't cancelled first.
        var comment = new byte[7 + 4 + 4 + 4 * comments + 1];
        "\x03vorbis"u8.CopyTo(comment);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(comment.AsSpan(11), (uint)comments);
        var file = Laid(comment, VorbisBuild.Minimal().Packet());
        if (cancels)
        {
            Assert.ThrowsAny<OperationCanceledException>(() => Read(file, ct: Cancelled));
        }
        else
        {
            Assert.Throws<AudioFormatException>(() => Read(file, ct: Cancelled));
        }
    }

    [Theory]
    [InlineData(50, false)]
    [InlineData(300, true)]
    public void Walking_a_comment_over_many_pages_checks_cancellation_every_256_pages(int pages, bool cancels)
    {
        // A vendor string over that many pages of one segment, the framing bit cleared.
        var comment = VendorComment(pages * 255);
        comment[^1] = 0;
        var file = Laid(comment, VorbisBuild.Minimal().Packet(), segmentsPerPage: 1);
        var stream = OggStream.FindVorbis(file, new SourceBudget(long.MaxValue), CancellationToken.None);
        var read = () => VorbisSetup.Read(file, stream, AudioOpenLimits.Default, new SourceBudget(long.MaxValue), Cancelled);
        if (cancels)
        {
            Assert.ThrowsAny<OperationCanceledException>(read);
        }
        else
        {
            Assert.Throws<AudioFormatException>(read);
        }
    }

    [Fact]
    public void A_comment_page_without_a_granule_is_malformed()
    {
        var setup = VorbisBuild.Minimal().Packet();
        Malformed(OggBuild.File(OggBuild.Stream(1, [VorbisBuild.Id(), VorbisBuild.Comment(), setup, [0]],
            breakAfter: new HashSet<int> { 0, 1, 2 }, granuleOf: i => i == 1 ? -1 : i <= 2 ? 0 : 64)));

        // Comment and setup sharing a page, as encoders lay them out, read.
        Read(VorbisBuild.File(VorbisBuild.Minimal()));
    }

    [Fact]
    public void A_setup_spanning_many_pages_reads()
    {
        var minimal = VorbisBuild.Minimal();
        var big = minimal with { Books = [.. minimal.Books, new TestBook(1, Enumerable.Repeat(11, 2048).ToArray())] };
        var setup = big.Packet();
        Assert.True(setup.Length > 3 * 255);
        var pages = OggBuild.Stream(1, [VorbisBuild.Id(), VorbisBuild.Comment(), setup, [0]], segmentsPerPage: 1,
            breakAfter: new HashSet<int> { 0, 2 }, granuleOf: i => i <= 2 ? 0 : 64);
        Assert.True(pages.Count > 5);
        Assert.Equal(2, Read(OggBuild.File(pages)).Codebooks.Count);
    }

    [Fact]
    public void A_real_setup_cut_anywhere_is_malformed()
    {
        var real = File.ReadAllBytes(OggBuild.FixturePath("sine-stereo-44k.ogg"));
        var packets = new OggPackets(real, OggStream.FindVorbis(real, new SourceBudget(long.MaxValue), CancellationToken.None), CancellationToken.None);
        var buffer = new byte[1 << 16];
        packets.TryNext(buffer, out _);
        packets.TryNext(buffer, out _);
        packets.TryNext(buffer, out var setupPacket);
        var setup = buffer[..setupPacket.Length];
        Read(VorbisBuild.File(VorbisBuild.Id(2), setup));
        for (var length = 0; length < setup.Length; length++)
        {
            var cut = setup[..length];
            Assert.Throws<AudioFormatException>(() => Read(VorbisBuild.File(VorbisBuild.Id(2), cut)));
        }
    }

    [Fact]
    public void Headers_spanning_many_pages_read()
    {
        var comment = new BitWriter().Bytes("\x03vorbis"u8).Write(1000, 32).Bytes(new byte[1000]).Write(0, 32).Flag(true).ToArray();
        var pages = OggBuild.Stream(1, [VorbisBuild.Id(), comment, VorbisBuild.Minimal().Packet(), [0]], segmentsPerPage: 2,
            breakAfter: new HashSet<int> { 0, 2 }, granuleOf: i => i <= 2 ? 0 : 64);
        Assert.True(pages.Count > 4);
        Read(OggBuild.File(pages));
    }

    [Fact]
    public void A_vector_table_past_the_budget_is_too_large()
    {
        // 2^20 entries of 16 dimensions with lookup 1: a handful of bits that unpack to 64 MiB.
        var huge = new TestBook(16, [])
        {
            Raw = w => w.Write(0x564342, 24).Write(16, 16).Write(1 << 20, 24).Flag(true).Write(19, 5).Write(1 << 20, 21)
                .Write(1, 4).Write(0, 32).Write(VorbisBuild.Float(1, 0), 32).Write(0, 4).Flag(false).Write(0, 1).Write(1, 1),
        };
        var minimal = VorbisBuild.Minimal();
        Assert.Equal(AudioLimit.SourceMemory, TooLarge(VorbisBuild.File(minimal with { Books = [minimal.Books[0], huge] })));
    }

    [Fact]
    public void A_lookup_2_table_past_the_budget_is_too_large()
    {
        // 2 entries of 2000 dimensions, each value a bit in the packet: 500 bytes that unpack to 16 KB.
        var minimal = VorbisBuild.Minimal();
        var wide = new TestBook(2000, [1, 1]) { Lookup = 2, Multiplicands = new uint[4000] };
        var file = VorbisBuild.File(minimal with { Books = [minimal.Books[0], wide] });
        Assert.Equal(AudioLimit.SourceMemory, TooLarge(file, AudioOpenLimits.Default with { MostSourceBytes = 8192 }));
        Read(file);
    }

    /// <summary>A setup at the format's widest: 64 floors of 65 values, 64 residues, 64 mappings, 64 modes.</summary>
    private static TestSetup Widest()
    {
        var minimal = VorbisBuild.Minimal();
        var floor = new TestFloor(Enumerable.Repeat(0, 21).ToArray(), [(3, 0, -1, [-1])], 1, 8, Enumerable.Range(1, 63).ToArray());
        var residue = new TestResidue(1, 0, 64, 8, 0, [[0, -1, -1, -1, -1, -1, -1, -1], [-1, 0, 0, -1, -1, -1, -1, -1]]);
        return minimal with
        {
            Floors = Enumerable.Repeat(floor, 64).ToArray(),
            Residues = Enumerable.Repeat(residue, 64).ToArray(),
            Mappings = Enumerable.Range(0, 64).Select(i => new TestMapping([], [0], [(i, 63 - i)])).ToArray(),
            Modes = Enumerable.Range(0, 64).Select(i => (i % 2 == 0, i)).ToArray(),
        };
    }

    /// <summary>Finds the stream and reads its setup through one budget, as opening does.</summary>
    private static VorbisSetup Open(byte[] file, SourceBudget budget)
    {
        var stream = OggStream.FindVorbis(file, budget, CancellationToken.None);
        return VorbisSetup.Read(file, stream, AudioOpenLimits.Default, budget, CancellationToken.None);
    }

    /// <summary>The minimal stream after the BOS pages of <paramref name="others"/> unrelated streams.</summary>
    private static byte[] AfterManyStreams(int others)
    {
        var group = Enumerable.Range(10, others).Select(i => new TestPage((uint)i, 0, TestPage.Bos, -1, [], []));
        var minimal = OggBuild.Stream(1, [VorbisBuild.Id(), VorbisBuild.Comment(), VorbisBuild.Minimal().Packet(), [0]],
            breakAfter: new HashSet<int> { 0, 2 }, granuleOf: i => i <= 2 ? 0 : 64);
        return OggBuild.File([minimal[0], .. group, .. minimal.Skip(1)]);
    }

    [Fact]
    public void Everything_finding_a_stream_and_reading_its_setup_allocates_is_taken_from_the_budget_first()
    {
        foreach (var file in new[]
                 {
                     VorbisBuild.File(Widest()), File.ReadAllBytes(OggBuild.FixturePath("sine-stereo-44k.ogg")), AfterManyStreams(5000),
                 })
        {
            Open(file, new SourceBudget(long.MaxValue));

            var budget = new SourceBudget(long.MaxValue);
            var before = GC.GetAllocatedBytesForCurrentThread();
            var setup = Open(file, budget);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(allocated <= budget.Taken, $"Allocated {allocated} bytes, took {budget.Taken}.");

            // What is held after is the setup and the stream (counted as one small object).
            Assert.Equal(budget.Held, setup.Bytes + SourceBudget.ObjectBytes);

            Open(file, new SourceBudget(budget.Peak));
            Assert.Equal(AudioLimit.SourceMemory,
                Assert.Throws<AudioLimitException>(() => Open(file, new SourceBudget(budget.Peak - 1))).Limit);
        }
    }

    [Fact]
    public async Task The_opener_holds_ogg_files_to_its_source_limit()
    {
        var limited = new AudioOpener(AudioOpenLimits.Default with { MostSourceBytes = 16_384 });
        var open = await limited.OpenAsync(AfterManyStreams(5000));
        Assert.Equal(AudioLimit.SourceMemory, Assert.IsType<AudioOpen.TooLarge>(open).Limit);

        // Without memory no Ogg file opens; a WAV file needs none of it.
        var none = new AudioOpener(AudioOpenLimits.Default with { MostSourceBytes = 0 });
        Assert.Equal(AudioLimit.SourceMemory, Assert.IsType<AudioOpen.TooLarge>(await none.OpenAsync(VorbisBuild.File(VorbisBuild.Minimal()))).Limit);
        Assert.IsType<AudioOpen.Opened>(await none.OpenAsync(Wav.Pcm16(8000, 1, [0f, 0.5f])));

        Assert.Throws<ArgumentOutOfRangeException>(() => new AudioOpener(AudioOpenLimits.Default with { MostSourceBytes = -1 }));
    }

    [Fact]
    public void Many_streams_before_a_small_vorbis_stream_can_pass_the_budget()
    {
        var file = AfterManyStreams(5000);
        Assert.Equal(AudioLimit.SourceMemory, TooLarge(file, AudioOpenLimits.Default with { MostSourceBytes = 16_384 }));
        Read(VorbisBuild.File(VorbisBuild.Minimal()), AudioOpenLimits.Default with { MostSourceBytes = 16_384 });
    }

    [Fact]
    public void The_budget_holds_at_its_peak_and_fails_one_byte_below()
    {
        var file = File.ReadAllBytes(OggBuild.FixturePath("sine-stereo-44k.ogg"));
        var stream = OggStream.FindVorbis(file, new SourceBudget(long.MaxValue), CancellationToken.None);
        var budget = new SourceBudget(long.MaxValue);
        VorbisSetup.Read(file, stream, AudioOpenLimits.Default, budget, CancellationToken.None);
        var peak = budget.Peak;
        VorbisSetup.Read(file, stream, AudioOpenLimits.Default, new SourceBudget(peak), CancellationToken.None);
        Assert.Equal(AudioLimit.SourceMemory, Assert.Throws<AudioLimitException>(() =>
            VorbisSetup.Read(file, stream, AudioOpenLimits.Default, new SourceBudget(peak - 1), CancellationToken.None)).Limit);
    }

    [Fact]
    public void Reading_a_setup_can_be_cancelled()
    {
        var file = File.ReadAllBytes(OggBuild.FixturePath("sine-stereo-44k.ogg"));
        var stream = OggStream.FindVorbis(file, new SourceBudget(long.MaxValue), CancellationToken.None);
        Assert.ThrowsAny<OperationCanceledException>(() => VorbisSetup.Read(file, stream, AudioOpenLimits.Default,
            new SourceBudget(long.MaxValue), new CancellationToken(canceled: true)));
    }
}
