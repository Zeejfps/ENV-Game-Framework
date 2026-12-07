using System.Buffers.Binary;

namespace ZGF.Audio.Tests;

/// <summary>Damaged Ogg Vorbis, its pages' CRCs made good again so the damage reaches the decoder (milestone 7): every
/// open gives one of the four results, and a source that opens reads and seeks without throwing, finite and within ±1,
/// in bounded time and without allocating.</summary>
public class VorbisFuzzTests
{
    // Every fixture, and the benchmark's.
    public static TheoryData<string> Sources => [.. VorbisDecoderTests.Fixtures, "bench-stereo-44k-q6"];

    // How long one case may take, open to last read; one that takes longer is taken to hang.
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(5);

    /// <summary>A file's pages, parsed as they are written (the file is a fixture, so they are whole), and what follows
    /// the last whole one (a file cut short ends inside a page).</summary>
    internal static (List<TestPage> Pages, byte[] Tail) Pages(byte[] file)
    {
        var pages = new List<TestPage>();
        var at = 0;
        while (at + 27 <= file.Length && at + 27 + file[at + 26] <= file.Length)
        {
            var count = file[at + 26];
            if (at + 27 + count + file.AsSpan(at + 27, count).ToArray().Sum(l => l) > file.Length)
            {
                break;
            }

            var lacing = file.AsSpan(at + 27, count).ToArray();
            var length = lacing.Sum(l => l);
            pages.Add(new TestPage(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at + 14)),
                BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at + 18)), file[at + 5],
                BinaryPrimitives.ReadInt64LittleEndian(file.AsSpan(at + 6)), lacing,
                file.AsSpan(at + 27 + count, length).ToArray()));
            at += 27 + count + length;
        }

        return (pages, file[at..]);
    }

    // A seed from the name alone (string hashes differ from run to run).
    private static int SeedOf(string name) => name.Aggregate(17, (seed, c) => seed * 31 + c);

    // One to four changes to the pages: bits flipped in a body, a lacing value changed (the body kept to the lacing),
    // a granule moved, a page dropped or repeated. Two in three land on an audio page (from the third on), so small
    // files get past the opener too; the rest anywhere.
    private static byte[] Mutate(List<TestPage> original, byte[] tail, Random random)
    {
        var pages = original.ToList();
        for (var change = random.Next(1, 5); change > 0; change--)
        {
            var p = pages.Count > 2 && random.Next(3) > 0 ? random.Next(2, pages.Count) : random.Next(pages.Count);
            var page = pages[p];
            switch (random.Next(10))
            {
                case < 5 when page.Body.Length > 0:
                {
                    var body = page.Body.ToArray();
                    for (var flips = random.Next(1, 9); flips > 0; flips--)
                    {
                        body[random.Next(body.Length)] ^= (byte)(1 << random.Next(8));
                    }

                    pages[p] = page with { Body = body };
                    break;
                }
                case 5 or 6 when page.Lacing.Length > 0:
                {
                    var lacing = page.Lacing.ToArray();
                    lacing[random.Next(lacing.Length)] = (byte)random.Next(256);
                    var body = new byte[lacing.Sum(l => l)];
                    page.Body.AsSpan(0, Math.Min(body.Length, page.Body.Length)).CopyTo(body);
                    pages[p] = page with { Lacing = lacing, Body = body };
                    break;
                }
                case 7:
                    pages[p] = page with
                    {
                        Granule = random.Next(4) switch
                        {
                            0 => -1,
                            1 => page.Granule + random.Next(-3000, 3000),
                            2 => random.NextInt64(),
                            _ => 0,
                        },
                    };
                    break;
                case 8 when pages.Count > 1:
                    pages.RemoveAt(p);
                    break;
                default:
                    pages.Insert(p, page);
                    break;
            }
        }

        return [.. OggBuild.File(pages), .. tail];
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public void Damaged_files_open_as_one_of_four_results_and_play_safely(string name)
    {
        var (pages, tail) = Pages(File.ReadAllBytes(OggBuild.FixturePath(name + ".ogg")));
        var random = new Random(SeedOf(name));
        var results = new Dictionary<string, int>();
        for (var trial = 0; trial < 40; trial++)
        {
            var kind = Case(Mutate(pages, tail, random), random.Next(), $"{name}, trial {trial}");
            results[kind] = results.GetValueOrDefault(kind) + 1;
        }

        // Some damage must get as far as playing, or this tests nothing past the opener.
        Assert.True(results.GetValueOrDefault("opened") >= 4, string.Join(", ", results));
    }

    [Theory]
    [InlineData("synthetic-submaps")]
    [InlineData("synthetic-floor-extremes")]
    [InlineData("synthetic-residue-edges")]
    [InlineData("sweep-stereo-22k-q3")]
    [InlineData("layout-8")]
    public void Setups_with_bits_flipped_open_as_one_of_four_results_and_play_safely(string name)
    {
        // Bits flipped in the setup header, the third packet, wherever its pages put it.
        var (pages, tail) = Pages(File.ReadAllBytes(OggBuild.FixturePath(name + ".ogg")));
        var setup = BytesOfPacket(pages, 2);
        var random = new Random(SeedOf(name));
        var opened = 0;
        for (var trial = 0; trial < 60; trial++)
        {
            var changed = pages.ToList();
            for (var flips = random.Next(1, 4); flips > 0; flips--)
            {
                var (p, at) = setup[random.Next(setup.Count)];
                var body = changed[p].Body.ToArray();
                body[at] ^= (byte)(1 << random.Next(8));
                changed[p] = changed[p] with { Body = body };
            }

            if (Case([.. OggBuild.File(changed), .. tail], random.Next(), $"{name}, trial {trial}") == "opened")
            {
                opened++;
            }
        }

        // Flips in codebook values, floor positions and the like leave a setup that reads.
        Assert.True(opened >= 3, $"only {opened} of the damaged setups opened");
    }

    [Fact]
    public void Setups_and_audio_made_at_random_open_as_one_of_four_results_and_play_safely()
    {
        // Setups the builders make from random choices, most of them valid, each with random audio packets.
        var random = new Random(2026);
        var results = new Dictionary<string, int>();
        for (var trial = 0; trial < 150; trial++)
        {
            var setup = RandomSetup(random);
            var seed = random.Next();
            var file = VorbisSynthetic.Stream(setup, VorbisSynthetic.Packets(setup, seed), seed);
            var kind = Case(file, seed, $"random setup {trial}");
            results[kind] = results.GetValueOrDefault(kind) + 1;
        }

        Assert.True(results.GetValueOrDefault("opened") >= 50, string.Join(", ", results));
    }

    // Channels 1 to 4; the six shared books and two more of random lookups; one to three floors and residues of any
    // type, bounds and partition size, their books at random; one or two mappings of random couplings (now and then
    // invalid) and submaps; one to four modes.
    private static TestSetup RandomSetup(Random random)
    {
        var channels = random.Next(1, 5);
        TestBook[] books = [.. VorbisSynthetic.Books(random), RandomBook(random), RandomBook(random)];
        int[] vectorBooks = [3, 4, 6, 7];
        var floors = Enumerable.Range(0, random.Next(1, 4))
            .Select(_ => VorbisSynthetic.Floor(random.Next(1, 5), random.Next(4, 11), random)).ToArray();
        var residues = Enumerable.Range(0, random.Next(1, 4)).Select(_ =>
        {
            var classbook = random.Next(2);
            var classes = classbook == 0 ? random.Next(1, 3) : random.Next(1, 5);
            var begin = random.Next(0, 300);
            return new TestResidue(random.Next(3), begin, begin + random.Next(0, 3000), random.Next(1, 33), classbook,
                [.. Enumerable.Range(0, classes).Select(_ => Enumerable.Range(0, 8)
                    .Select(_ => random.Next(3) == 0 ? vectorBooks[random.Next(vectorBooks.Length)] : -1).ToArray())]);
        }).ToArray();
        var mappings = Enumerable.Range(0, random.Next(1, 3)).Select(_ =>
        {
            var submaps = random.Next(1, Math.Min(channels, 2) + 1);
            var coupling = channels < 2 ? [] : Enumerable.Range(0, random.Next(0, channels))
                .Select(_ => (random.Next(channels), random.Next(channels))).Where(c => c.Item1 != c.Item2 || random.Next(20) == 0).ToArray();
            return new TestMapping(coupling, [.. Enumerable.Range(0, channels).Select(c => c % submaps)],
                [.. Enumerable.Range(0, submaps).Select(_ => (random.Next(floors.Length), random.Next(residues.Length)))]);
        }).ToArray();
        var modes = Enumerable.Range(0, random.Next(1, 5)).Select(_ => (random.Next(2) == 0, random.Next(mappings.Length))).ToArray();
        return new TestSetup(books, floors, residues, mappings, modes) { Channels = channels };
    }

    // A complete book of 2^n entries of n bits, n from 1 to 6, of 1 to 4 dimensions, with a lookup of type 1 or 2 of
    // random values.
    private static TestBook RandomBook(Random random)
    {
        var bits = random.Next(1, 7);
        var entries = 1 << bits;
        var dimensions = random.Next(1, 5);
        var lookup = random.Next(1, 3);
        var valueBits = random.Next(1, 5);
        var values = lookup == 1 ? (int)Math.Floor(Math.Pow(entries, 1.0 / dimensions) + 1e-9) : entries * dimensions;
        return new TestBook(dimensions, [.. Enumerable.Repeat(bits, entries)])
        {
            Lookup = lookup,
            Minimum = VorbisBuild.Float(-random.Next(1, 8), -random.Next(0, 4)),
            Delta = VorbisBuild.Float(random.Next(1, 8), -random.Next(1, 6)),
            ValueBits = valueBits,
            Sequenced = random.Next(4) == 0,
            Multiplicands = [.. Enumerable.Range(0, values).Select(_ => (uint)random.Next(1 << valueBits))],
        };
    }

    // Where packet `index`'s bytes are: each as its page and its place in that page's body.
    private static List<(int Page, int At)> BytesOfPacket(List<TestPage> pages, int index)
    {
        var where = new List<(int, int)>();
        var packet = 0;
        for (var p = 0; p < pages.Count && packet <= index; p++)
        {
            var at = 0;
            foreach (var lace in pages[p].Lacing)
            {
                if (packet == index)
                {
                    for (var b = 0; b < lace; b++)
                    {
                        where.Add((p, at + b));
                    }
                }

                at += lace;
                if (lace < 255)
                {
                    packet++;
                }
            }
        }

        Assert.NotEmpty(where);
        return where;
    }

    // One case, from its open to its last read, on a thread of its own: one that doesn't finish within the bound fails
    // the test. Its thread is left running: .NET can't stop a thread from outside, and the decoder takes no
    // cancellation mid-read by design. It is a background thread, so it doesn't hold the run open, and the run has
    // already failed, so what it slows after (the benchmark, say) is moot until the hang is fixed. What the open gave,
    // by name.
    private static string Case(byte[] file, int seed, string what)
    {
        var task = Task.Factory.StartNew(() =>
        {
            var open = AudioOpener.Open(file, AudioOpenLimits.Default, CancellationToken.None);
            if (open is AudioOpen.Opened opened)
            {
                PlaysSafely(opened.Source, new Random(seed), what);
            }

            return open switch
            {
                AudioOpen.Opened => "opened",
                AudioOpen.Malformed => "malformed",
                AudioOpen.TooLarge => "too large",
                AudioOpen.Unsupported => "unsupported",
                _ => throw new InvalidOperationException($"{what}: an open gave {open}."),
            };
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        if (Task.WhenAny(task, Task.Delay(Bound)).GetAwaiter().GetResult() != task)
        {
            Assert.Fail($"{what}: still running after {Bound}");
        }

        return task.GetAwaiter().GetResult();
    }

    // Reads it whole, then seeks to each end, past each, and at random, reading after each: nothing thrown, every
    // sample finite and within ±1, positions clamped, the end read as the end, and nothing allocated.
    private static void PlaysSafely(AudioSource source, Random random, string what)
    {
        var decoder = source.NewDecoder();
        var buffer = new float[777 * source.Channels];
        long[] targets = [-1, 0, source.Frames, source.Frames + 1, .. Enumerable.Range(0, 6).Select(_ => random.NextInt64(source.Frames + 1))];
        // What each seek gave, checked once measuring is done (asserting allocates).
        var positions = new long[targets.Length];
        var reads = new int[targets.Length];
        var before = GC.GetAllocatedBytesForCurrentThread();
        long total = 0;
        int read;
        while ((read = decoder.Read(buffer)) > 0)
        {
            total += read;
            CheckSamples(buffer.AsSpan(0, read * source.Channels), what);
        }

        for (var t = 0; t < targets.Length; t++)
        {
            decoder.Seek(targets[t]);
            positions[t] = decoder.Position;
            reads[t] = decoder.Read(buffer);
            CheckSamples(buffer.AsSpan(0, reads[t] * source.Channels), what);
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated == 0, $"{what}: reading allocated {allocated} bytes");
        Assert.Equal(source.Frames, total);
        for (var t = 0; t < targets.Length; t++)
        {
            var clamped = Math.Clamp(targets[t], 0, source.Frames);
            Assert.True(positions[t] == clamped, $"{what}: a seek to {targets[t]} went to {positions[t]}");
            Assert.True(reads[t] == Math.Min(777, source.Frames - clamped), $"{what}: {reads[t]} frames read at {clamped}");
        }
    }

    private static void CheckSamples(ReadOnlySpan<float> samples, string what)
    {
        foreach (var sample in samples)
        {
            if (!(sample >= -1f && sample <= 1f))
            {
                Assert.Fail($"{what}: a sample of {sample}");
            }
        }
    }
}
