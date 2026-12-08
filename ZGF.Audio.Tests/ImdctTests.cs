using ZGF.Audio.Decoding;
using ZGF.Audio.Decoding.Vorbis;

namespace ZGF.Audio.Tests;

public class ImdctTests
{
    [Theory]
    [InlineData(64)]
    [InlineData(128)]
    [InlineData(256)]
    [InlineData(512)]
    [InlineData(1024)]
    [InlineData(2048)]
    [InlineData(4096)]
    [InlineData(8192)]
    public void The_fast_inverse_matches_the_definition(int n)
    {
        var random = new Random(n);
        var spectrum = Enumerable.Range(0, n / 2).Select(_ => (float)(random.NextDouble() * 2 - 1)).ToArray();
        var imdct = new Imdct(n, new SourceBudget(long.MaxValue));
        var output = new float[n];
        imdct.Inverse(spectrum, output, new float[imdct.ScratchLength]);

        // y[i] = Σ X[k]·cos(2π/N·(i + ½ + N/4)·(k + ½)), in double.
        var worst = 0.0;
        var scale = 0.0;
        for (var i = 0; i < n; i++)
        {
            var sum = 0.0;
            for (var k = 0; k < n / 2; k++)
            {
                sum += spectrum[k] * Math.Cos(2 * Math.PI / n * (i + 0.5 + n / 4.0) * (k + 0.5));
            }

            worst = Math.Max(worst, Math.Abs(sum - output[i]));
            scale = Math.Max(scale, Math.Abs(sum));
        }

        Assert.True(worst <= scale * 1e-5, $"N={n}: off by {worst} of {scale}");
    }
}
