namespace ZGF.Audio.Decoding.Vorbis;

/// <summary>The inverse MDCT of one block size N, unscaled as Vorbis uses it (stb_vorbis' reference):
/// y[n] = Σₖ X[k]·cos(2π/N·(n + ½ + N/4)·(k + ½)) for N/2 inputs and N outputs. Computed as a DCT-IV of N/2 points
/// through an N/4-point complex FFT, then unfolded. Its tables are immutable and shared; the caller lends scratch.</summary>
internal sealed class Imdct
{
    private readonly int _n;
    private readonly int _quarter;
    private readonly float[] _preCos;
    private readonly float[] _preSin;
    private readonly float[] _postCos;
    private readonly float[] _postSin;
    private readonly float[] _fftCos;
    private readonly float[] _fftSin;
    private readonly int[] _reverse;

    /// <summary>The tables for block size <paramref name="n"/>, made through <paramref name="budget"/>.</summary>
    /// <exception cref="AudioLimitException">They would pass the budget.</exception>
    public Imdct(int n, SourceBudget budget)
    {
        if (n < 64 || (n & (n - 1)) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(n), n, "A Vorbis block is a power of two, at least 64.");
        }

        _n = n;
        var m = n / 2;
        _quarter = n / 4;
        _preCos = budget.Array<float>(_quarter);
        _preSin = budget.Array<float>(_quarter);
        _postCos = budget.Array<float>(_quarter);
        _postSin = budget.Array<float>(_quarter);
        for (var k = 0; k < _quarter; k++)
        {
            var pre = -Math.PI * (k + 0.25) / m;
            _preCos[k] = (float)Math.Cos(pre);
            _preSin[k] = (float)Math.Sin(pre);
            var post = -Math.PI * k / m;
            _postCos[k] = (float)Math.Cos(post);
            _postSin[k] = (float)Math.Sin(post);
        }

        _fftCos = budget.Array<float>(_quarter / 2);
        _fftSin = budget.Array<float>(_quarter / 2);
        for (var k = 0; k < _quarter / 2; k++)
        {
            var angle = -2 * Math.PI * k / _quarter;
            _fftCos[k] = (float)Math.Cos(angle);
            _fftSin[k] = (float)Math.Sin(angle);
        }

        _reverse = budget.Array<int>(_quarter);
        var bits = System.Numerics.BitOperations.Log2((uint)_quarter);
        for (var i = 0; i < _quarter; i++)
        {
            var r = 0;
            for (var b = 0; b < bits; b++)
            {
                r |= ((i >> b) & 1) << (bits - 1 - b);
            }

            _reverse[i] = r;
        }
    }

    public int Size => _n;

    /// <summary>The scratch <see cref="Inverse"/> needs, in floats.</summary>
    public int ScratchLength => _n / 2;

    /// <summary>Turns <paramref name="spectrum"/> (N/2 values) into <paramref name="output"/> (N samples).</summary>
    public void Inverse(ReadOnlySpan<float> spectrum, Span<float> output, Span<float> scratch)
    {
        var m = _n / 2;
        var re = scratch[.._quarter];
        var im = scratch[_quarter..(2 * _quarter)];

        // Pre-twiddle into bit-reversed order: z[k] = (X[2k] + i·X[M-1-2k])·e^(-iπ(k+¼)/M).
        for (var k = 0; k < _quarter; k++)
        {
            var a = spectrum[2 * k];
            var b = spectrum[m - 1 - 2 * k];
            var r = _reverse[k];
            re[r] = a * _preCos[k] - b * _preSin[k];
            im[r] = a * _preSin[k] + b * _preCos[k];
        }

        // Radix-2 forward FFT, in place.
        for (var size = 2; size <= _quarter; size *= 2)
        {
            var half = size / 2;
            var step = _quarter / size;
            for (var start = 0; start < _quarter; start += size)
            {
                for (var j = 0; j < half; j++)
                {
                    var c = _fftCos[j * step];
                    var s = _fftSin[j * step];
                    var p = start + j;
                    var q = p + half;
                    var tr = re[q] * c - im[q] * s;
                    var ti = re[q] * s + im[q] * c;
                    re[q] = re[p] - tr;
                    im[q] = im[p] - ti;
                    re[p] += tr;
                    im[p] += ti;
                }
            }
        }

        // Post-twiddle by e^(-iπn/M): u[2n] is its real part, u[M-1-2n] minus its imaginary part. u is the DCT-IV,
        // written into the output's second half for now.
        var u = output[m..];
        for (var k = 0; k < _quarter; k++)
        {
            var r = re[k] * _postCos[k] - im[k] * _postSin[k];
            var i = re[k] * _postSin[k] + im[k] * _postCos[k];
            u[2 * k] = r;
            u[m - 1 - 2 * k] = -i;
        }

        // Unfold: with j = n + M/2, y[n] is u[j] for j < M, -u[2M-1-j] below 2M, and -u[j-2M] beyond.
        var h = m / 2;

        // y[0..h) = u[h..m), from u (still in output[m..]) into output[0..h): no overlap.
        for (var n = 0; n < h; n++)
        {
            output[n] = u[n + h];
        }

        // y[h..h+m) = -u[2M-1-j] for j = n+h in [M, 2M): n in [h, h+M) reads u[m-1-(n-h)] = u[m+h-1-n], indices m-1 down
        // to 0. y[h+m..2m) = -u[j-2M] = -u[n-h-m], indices 0 up to h-1. Both read u, which lives in output[m..2m),
        // overlapping their writes; so copy u's first half to scratch first.
        var saved = scratch[..m];
        u.CopyTo(saved);
        for (var n = h; n < h + m; n++)
        {
            output[n] = -saved[m + h - 1 - n];
        }

        for (var n = h + m; n < 2 * m; n++)
        {
            output[n] = -saved[n - h - m];
        }
    }
}
