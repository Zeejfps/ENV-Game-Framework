namespace ZGF.Audio.Tests;

/// <summary>Hand-made Vorbis streams for the decode paths no encoder fixture takes: residue types 0 and 1, residue
/// begin and end inside the block, type 2 at offsets that aren't whole rounds of its channels, residues of no stage,
/// classbooks with more words than classes, several submaps, chains of coupling steps, every floor multiplier, floor
/// values past the range and past 15 bits, single-entry books, books with no entry used, window flags that disagree
/// with the blocks around them, and packets ending inside a floor or a residue. Their books are complete (or a single one-bit entry, which
/// either bit selects, or none), so audio packets are a prefix and then random bytes: every packet decodes as far as
/// its bytes go.
/// make-fixtures.sh writes them to Fixtures/Vorbis (through <see cref="VorbisSyntheticTests"/>) and has libvorbis
/// decode them for the reference.</summary>
internal static class VorbisSynthetic
{
    private const int ShortExponent = 8;
    private const int LongExponent = 11;

    public static IReadOnlyList<string> Names => ["synthetic-mono-r0", "synthetic-stereo-r1", "synthetic-stereo-r2",
        "synthetic-submaps", "synthetic-single-entry", "synthetic-empty-books", "synthetic-residue-edges",
        "synthetic-type2-unaligned", "synthetic-floor-extremes"];

    public static byte[] Make(string name) => name switch
    {
        "synthetic-mono-r0" => Stream(Mono(residueType: 0, shortMultiplier: 1, longMultiplier: 2), seed: 1),
        "synthetic-stereo-r1" => Stream(Stereo(residueType: 1, shortMultiplier: 3, longMultiplier: 4), seed: 2),
        "synthetic-stereo-r2" => Stream(Stereo(residueType: 2, shortMultiplier: 4, longMultiplier: 3), seed: 3),
        "synthetic-submaps" => Stream(Submaps(), seed: 4),
        "synthetic-single-entry" => Stream(SingleEntry(), seed: 5),
        "synthetic-empty-books" => Stream(EmptyBooks(), seed: 6),
        "synthetic-residue-edges" => Stream(ResidueEdges(), seed: 7),
        "synthetic-type2-unaligned" => Stream(Type2Unaligned(), seed: 8),
        "synthetic-floor-extremes" => Stream(FloorExtremes(), seed: 9),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No such synthetic stream."),
    };

    // Books 0 to 5, shared by every setup.
    private const int ClassBook = 0;     // dim 2, 4 entries: two classifications per word
    private const int Selector = 1;      // dim 1, 4 entries: a floor class's 2 subclass bits
    private const int Steps = 2;         // dim 1, 8 entries: floor values 0 to 7
    private const int Lattice = 3;       // dim 2, 16 entries, lookup 1: -1.5 to 1.5 in each value
    private const int Table = 4;         // dim 4, 16 entries, lookup 2: values from a table
    private const int Wide = 5;          // dim 1, 64 entries: floor values 0 to 63

    public static TestBook[] Books(Random random) =>
    [
        new TestBook(2, [2, 2, 2, 2]),
        new TestBook(1, [2, 2, 2, 2]),
        new TestBook(1, [3, 3, 3, 3, 3, 3, 3, 3]),
        new TestBook(2, [.. Enumerable.Repeat(4, 16)])
        {
            Lookup = 1, Minimum = VorbisBuild.Float(-3, -1), Delta = VorbisBuild.Float(1, 0), ValueBits = 2,
            Multiplicands = [0, 1, 2, 3],
        },
        new TestBook(4, [.. Enumerable.Repeat(4, 16)])
        {
            Lookup = 2, Minimum = VorbisBuild.Float(-1, 0), Delta = VorbisBuild.Float(1, -2), ValueBits = 3,
            Multiplicands = [.. Enumerable.Range(0, 64).Select(_ => (uint)random.Next(8))],
        },
        new TestBook(1, [.. Enumerable.Repeat(6, 64)]),
    ];

    // Eight points past the two ends, in three partitions of two classes; a class with subclasses picks each value's
    // book (one of them none), a class without takes the wide book.
    public static TestFloor Floor(int multiplier, int rangeBits, Random random) => new([0, 1, 0],
        [(3, 2, Selector, [Steps, -1, Wide, Steps]), (2, 0, -1, [Wide])], multiplier, rangeBits,
        [.. Enumerable.Range(1, (1 << rangeBits) - 1).OrderBy(_ => random.Next()).Take(8)]);

    // Two classifications: the first one pass of lattice vectors, the second three passes of both books.
    public static TestResidue Residue(int type, int begin, int end) => new(type, begin, end, 8, ClassBook,
    [
        [Lattice, -1, -1, -1, -1, -1, -1, -1],
        [Table, -1, Lattice, -1, -1, -1, -1, Table],
    ]);

    public static TestSetup Mono(int residueType, int shortMultiplier, int longMultiplier)
    {
        var random = new Random(residueType * 10 + shortMultiplier);
        return new TestSetup(Books(random),
            [Floor(shortMultiplier, 7, random), Floor(longMultiplier, 10, random)],
            [Residue(residueType, 8, 120), Residue(residueType, 40, 3000)],
            [new TestMapping([], [0], [(0, 0)]), new TestMapping([], [0], [(1, 1)])],
            [(false, 0), (true, 1)]);
    }

    private static TestSetup Stereo(int residueType, int shortMultiplier, int longMultiplier) =>
        Mono(residueType, shortMultiplier, longMultiplier) with
        {
            Channels = 2,
            Mappings = [new TestMapping([(0, 1)], [0, 0], [(0, 0)]), new TestMapping([(1, 0)], [0, 0], [(1, 1)])],
        };

    // Four channels in two submaps (0 and 2 on residue type 2, 1 and 3 on type 1), coupled in a chain of three steps.
    private static TestSetup Submaps()
    {
        var random = new Random(40);
        return new TestSetup(Books(random),
            [Floor(2, 7, random), Floor(1, 8, random), Floor(4, 10, random), Floor(3, 9, random)],
            [Residue(2, 0, 256), Residue(1, 16, 128), Residue(2, 0, 2048), Residue(1, 0, 1000)],
            [
                new TestMapping([(0, 1), (1, 2), (2, 3)], [0, 1, 0, 1], [(0, 0), (1, 1)]),
                new TestMapping([(3, 0), (2, 1)], [1, 0, 1, 0], [(2, 2), (3, 3)]),
            ],
            [(false, 0), (true, 1)]) { Channels = 4 };
    }

    // Mono, with some of the floor's and the residue's books swapped for single one-bit entries.
    private static TestSetup SingleEntry()
    {
        var setup = Mono(residueType: 1, shortMultiplier: 2, longMultiplier: 2);
        TestBook[] books =
        [
            .. setup.Books,
            new TestBook(1, [1]),
            new TestBook(2, [0, 0, 1, 0]) { Lookup = 1, Minimum = VorbisBuild.Float(1, -1), ValueBits = 1, Multiplicands = [0, 1] },
        ];
        var single = books.Length - 2;
        var sparse = books.Length - 1;
        var floor = setup.Floors[0] with { Classes = [(3, 2, Selector, [single, Steps, single, -1]), (2, 0, -1, [Wide])] };
        TestResidue residue = Residue(1, 0, 128) with
        {
            Books = [[sparse, -1, -1, -1, -1, -1, -1, -1], [Lattice, sparse, -1, -1, -1, -1, -1, -1]],
        };
        return setup with { Books = books, Floors = [floor, setup.Floors[1]], Residues = [residue, setup.Residues[1]] };
    }

    // Stereo, with books of no entry in the floor (a class's subclass book) and the residue (a stage book).
    private static TestSetup EmptyBooks()
    {
        var setup = Stereo(residueType: 1, shortMultiplier: 2, longMultiplier: 1);
        TestBook[] books =
        [
            .. setup.Books,
            new TestBook(1, [0, 0, 0, 0]),
            new TestBook(2, [0, 0, 0, 0]) { Lookup = 1, ValueBits = 1, Multiplicands = [0, 1] },
        ];
        var floorBook = books.Length - 2;
        var stageBook = books.Length - 1;
        var floor = setup.Floors[0] with { Classes = [(3, 2, Selector, [Steps, floorBook, Steps, Wide]), (2, 0, -1, [Wide])] };
        TestResidue residue = Residue(1, 0, 128) with
        {
            Books = [[Lattice, -1, -1, -1, -1, -1, -1, -1], [Table, stageBook, Lattice, -1, -1, -1, -1, -1]],
        };
        return setup with { Books = books, Floors = [floor, setup.Floors[1]], Residues = [residue, setup.Residues[1]] };
    }

    // Two channels in two submaps, uncoupled. Each mode has a residue of no stage (whose classwords are never read)
    // beside one whose classbook has a word more than its three classifications make (which stops it).
    private static TestSetup ResidueEdges()
    {
        var random = new Random(70);
        int[] none = [-1, -1, -1, -1, -1, -1, -1, -1];
        int[][] three = [[Lattice, -1, -1, -1, -1, -1, -1, -1], [Table, -1, Lattice, -1, -1, -1, -1, -1], [Lattice, Lattice, -1, -1, -1, -1, -1, -1]];
        return new TestSetup(Books(random),
            [Floor(2, 7, random), Floor(3, 10, random)],
            [
                new TestResidue(1, 0, 128, 8, ClassBook, [none, none]),
                new TestResidue(1, 0, 128, 8, Selector, three),
                new TestResidue(0, 0, 1024, 8, ClassBook, [none, none]),
                new TestResidue(0, 40, 1000, 8, Selector, three),
            ],
            [new TestMapping([], [0, 1], [(0, 0), (0, 1)]), new TestMapping([], [1, 0], [(1, 2), (1, 3)])],
            [(false, 0), (true, 1)]) { Channels = 2 };
    }

    // Three channels on one residue of type 2 whose begin and partition size aren't multiples of 3.
    private static TestSetup Type2Unaligned()
    {
        var random = new Random(80);
        return new TestSetup(Books(random),
            [Floor(1, 7, random), Floor(2, 10, random)],
            [new TestResidue(2, 5, 301, 6, ClassBook, Residue(2, 0, 0).Books), new TestResidue(2, 7, 2900, 10, ClassBook, Residue(2, 0, 0).Books)],
            [new TestMapping([(0, 1)], [0, 0, 0], [(0, 0)]), new TestMapping([(2, 0)], [0, 0, 0], [(1, 1)])],
            [(false, 0), (true, 1)]) { Channels = 3 };
    }

    // Mono, its floors' values from a book of 65536 entries, so reconstructed points pass 15 bits either way, and with
    // multiplier 3 its first two points past the range (7 bits for a range of 86).
    private static TestSetup FloorExtremes()
    {
        var setup = Mono(residueType: 1, shortMultiplier: 3, longMultiplier: 4);
        TestBook[] books = [.. setup.Books, new TestBook(1, [.. Enumerable.Repeat(16, 65536)]) { Ordered = true }];
        var huge = books.Length - 1;
        (int, int, int, int[])[] classes = [(3, 2, Selector, [huge, Steps, huge, -1]), (2, 0, -1, [huge])];
        return setup with
        {
            Books = books,
            Floors = [setup.Floors[0] with { Classes = classes }, setup.Floors[1] with { Classes = classes }],
        };
    }

    /// <summary>400 audio packets, each a mode of the setup at random with random window flags, then 0 to 600 random
    /// bytes; with each its block size.</summary>
    public static List<(byte[] Packet, int? Block)> Packets(TestSetup setup, int seed)
    {
        var random = new Random(seed);
        var modeBits = VorbisBuild.Ilog(setup.Modes.Length - 1);
        var packets = new List<(byte[], int?)>();
        for (var k = 0; k < 400; k++)
        {
            var mode = random.Next(setup.Modes.Length);
            var isLong = setup.Modes[mode].Long;
            var w = new BitWriter().Write(0, 1).Write((uint)mode, modeBits);
            if (isLong)
            {
                w.Flag(random.Next(2) == 0).Flag(random.Next(2) == 0);
            }

            var rest = new byte[random.Next(4) == 0 ? random.Next(0, 8) : random.Next(8, 600)];
            random.NextBytes(rest);
            packets.Add((w.Bytes(rest).ToArray(), 1 << (isLong ? LongExponent : ShortExponent)));
        }

        return packets;
    }

    private static byte[] Stream(TestSetup setup, int seed) => Stream(setup, Packets(setup, seed), seed);

    /// <summary>The headers and <paramref name="packets"/> in pages: a page every few packets, its granule the frames
    /// decoded through its last packet (a packet of no block decodes none and leaves the overlap be), the last page's
    /// exactly the stream's end.</summary>
    public static byte[] Stream(TestSetup setup, IReadOnlyList<(byte[] Packet, int? Block)> packets, int seed)
    {
        var random = new Random(seed);
        var decoded = new long[packets.Count];
        var previous = 0;
        long total = 0;
        for (var k = 0; k < packets.Count; k++)
        {
            var block = packets[k].Block;
            if (block != null)
            {
                total += previous == 0 ? 0 : previous / 4 + block.Value / 4;
                previous = block.Value;
            }

            decoded[k] = total;
        }

        var breaks = new HashSet<int> { 0, 2 };
        for (var k = 0; k < packets.Count; k += random.Next(1, 7))
        {
            breaks.Add(k + 3);
        }

        var pages = OggBuild.Stream(0x5EED, [VorbisBuild.Id(setup.Channels, 44100, ShortExponent, LongExponent),
            VorbisBuild.Comment(), setup.Packet(), .. packets.Select(p => p.Packet)], breakAfter: breaks,
            granuleOf: i => i <= 2 ? 0 : decoded[i - 3]);
        return OggBuild.File(pages);
    }
}
