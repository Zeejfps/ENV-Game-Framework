using ZGF.Audio.Decoding.Mp3;

namespace ZGF.Audio.Tests;

/// <summary>Damaged MP3: every open gives one of the four results, and a source that opens reads and seeks without
/// throwing, finite and within ±1, in bounded time and without allocating.</summary>
public class Mp3FuzzTests
{
    // How long one case may take, open to last read; one that takes longer is taken to hang.
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(5);

    // A seed from the name alone (string hashes differ from run to run).
    private static int SeedOf(string name) => name.Aggregate(17, (seed, c) => seed * 31 + c);

    // One to four changes: bits flipped in a frame (its side information and main data most often, its header now and
    // then), a frame dropped, repeated or swapped with the next, junk put between frames, or the file cut short.
    private static byte[] Mutate(byte[] file, Mp3Frame[] frames, Random random)
    {
        var bytes = file.ToList();
        var offsets = frames.Select(f => f.Offset).ToList();
        for (var change = random.Next(1, 5); change > 0; change--)
        {
            var f = random.Next(offsets.Count - 1);
            var start = offsets[f];
            var length = offsets[f + 1] - start;
            switch (random.Next(12))
            {
                case < 6:
                    for (var flips = random.Next(1, 9); flips > 0; flips--)
                    {
                        bytes[start + 4 + random.Next(length - 4)] ^= (byte)(1 << random.Next(8));
                    }

                    break;
                case 6:
                    bytes[start + random.Next(4)] ^= (byte)(1 << random.Next(8));
                    break;
                case 7:
                    bytes.RemoveRange(start, length);
                    return [.. bytes];
                case 8:
                    bytes.InsertRange(start, bytes.GetRange(start, length));
                    return [.. bytes];
                case 9:
                {
                    var frame = bytes.GetRange(start, length);
                    bytes.RemoveRange(start, length);
                    bytes.InsertRange(Math.Min(start + (offsets[Math.Min(f + 2, offsets.Count - 1)] - offsets[f + 1]), bytes.Count), frame);
                    return [.. bytes];
                }
                case 10:
                {
                    var junk = new byte[random.Next(1, 3000)];
                    random.NextBytes(junk);
                    bytes.InsertRange(start, junk);
                    return [.. bytes];
                }
                default:
                    return [.. bytes.GetRange(0, random.Next(bytes.Count))];
            }
        }

        return [.. bytes];
    }

    [Theory]
    [MemberData(nameof(Mp3DecoderTests.Fixtures), MemberType = typeof(Mp3DecoderTests))]
    public void Damaged_files_open_as_one_of_four_results_and_play_safely(string name)
    {
        var file = Mp3Reference.File(name);
        var stream = Mp3DecoderTests.Open(file).Stream;
        var frames = stream.Index[..stream.FrameCount];
        var random = new Random(SeedOf(name));
        var results = new Dictionary<string, int>();
        for (var trial = 0; trial < 40; trial++)
        {
            var kind = Case(frames.Length > 2 ? Mutate(file, frames, random) : file[..random.Next(file.Length)], random.Next(),
                $"{name}, trial {trial}");
            results[kind] = results.GetValueOrDefault(kind) + 1;
        }

        // Damage often leaves frames to play, or this tests nothing past the opener.
        Assert.True(results.GetValueOrDefault("opened") >= 10, string.Join(", ", results));
    }

    [Fact]
    public void Random_bytes_after_an_mp3_header_open_as_one_of_four_results_and_play_safely()
    {
        var random = new Random(2026);
        var header = Mp3Reference.File("sine-stereo-44k")[..4];
        for (var trial = 0; trial < 200; trial++)
        {
            var file = new byte[random.Next(4, 20_000)];
            random.NextBytes(file);
            header.CopyTo(file, 0);
            Case(file, random.Next(), $"random trial {trial}");
        }
    }

    // One case, from its open to its last read, on a thread of its own: one that doesn't finish within the bound fails
    // the test (its thread is left running, as .NET can't stop it). What the open gave, by name.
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
