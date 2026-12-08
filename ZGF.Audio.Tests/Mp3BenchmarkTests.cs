using System.Diagnostics;
using System.Reflection;
using Xunit.Abstractions;
using ZGF.Audio.Decoding.Mp3;

namespace ZGF.Audio.Tests;

/// <summary>The bar for decode speed the Vorbis decoder is held to: 44.1 kHz stereo at least 100 times real time on one
/// core. Run alone, the best of many runs after a warm-up.</summary>
[Collection(AloneCollection.Name)]
public class Mp3BenchmarkTests(ITestOutputHelper output)
{
    [Fact]
    public void Decoding_44k_stereo_runs_at_least_100_times_real_time()
    {
        // Five seconds of noise at 320 kb/s: the most bits a second.
        var decoder = Mp3DecoderTests.OpenFixture("bench-stereo-44k-320").Decoder;
        Assert.Equal(220_500, decoder.Frames);
        var buffer = new float[4096 * 2];
        // A run takes a few milliseconds, so it takes many for the JIT's tiers to have optimized the decoder.
        var best = TimeSpan.MaxValue;
        for (var run = 0; run < 40; run++)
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
            Assert.Equal(220_500, frames);
            if (run > 0)
            {
                best = clock.Elapsed < best ? clock.Elapsed : best;
            }
        }

        // The bar is for the code as it ships; in a debug build, whose JIT doesn't optimize, it only guards against a
        // slower algorithm.
        var optimized = typeof(Mp3Decoder).Assembly.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled != true;
        var bar = optimized ? 100 : 30;
        var times = 5.0 / best.TotalSeconds;
        output.WriteLine($"{times:F0} times real time ({best.TotalMilliseconds:F1} ms for 5 s), {(optimized ? "optimized" : "unoptimized")}");
        Assert.True(times >= bar, $"{times:F0} times real time, under {bar}");
    }
}
