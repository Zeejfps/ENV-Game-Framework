using System.Diagnostics;
using System.Reflection;
using Xunit.Abstractions;
using ZGF.Audio.Decoding.Vorbis;

namespace ZGF.Audio.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AloneCollection
{
    public const string Name = "Alone";
}

/// <summary>The plan's bar for decode speed (milestone 7): 44.1 kHz stereo at least 100 times real time on one core.
/// Run alone, so other tests don't share the core; the best of several runs after a warm-up, so the JIT has done its
/// work and a stray pause doesn't count.</summary>
[Collection(AloneCollection.Name)]
public class VorbisBenchmarkTests(ITestOutputHelper output)
{
    [Fact]
    public void Decoding_44k_stereo_runs_at_least_100_times_real_time()
    {
        // Five seconds of noise under tones at quality 6: the most bits a second of the fixtures.
        var decoder = VorbisDecoderTests.OpenFixture("bench-stereo-44k-q6").Decoder;
        Assert.Equal(220_500, decoder.Frames);
        var buffer = new float[4096 * 2];
        var best = TimeSpan.MaxValue;
        for (var run = 0; run < 8; run++)
        {
            decoder.Seek(0);
            var clock = Stopwatch.StartNew();
            var frames = 0L;
            int read;
            while ((read = decoder.Read(buffer)) > 0)
            {
                frames += read;
            }

            clock.Stop();

            // Every run decodes all five seconds, or its time means nothing.
            Assert.Equal(220_500, frames);
            Assert.Equal(220_500, decoder.Position);

            if (run > 0)
            {
                best = clock.Elapsed < best ? clock.Elapsed : best;
            }
        }

        // The bar is for the code as it ships. A debug build turns the JIT's optimizer off (about half the speed
        // here), so there it only guards against a slower algorithm.
        var optimized = typeof(VorbisDecoder).Assembly.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled != true;
        var bar = optimized ? 100 : 40;
        var times = 5.0 / best.TotalSeconds;
        output.WriteLine($"{times:F0} times real time ({best.TotalMilliseconds:F1} ms for 5 s), {(optimized ? "optimized" : "unoptimized")}");
        Assert.True(times >= bar, $"{times:F0} times real time, under {bar}");
    }
}
