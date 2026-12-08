namespace ZGF.Audio.Decoding.Vorbis;

/// <summary>Floor 1's part in decoding a packet: reading a channel's curve and shaping its spectrum by it.</summary>
internal sealed partial class Floor1
{
    /// <summary>Reads a channel's floor from its packet (Vorbis I §7.2.3) into <paramref name="ys"/> (at least
    /// <see cref="Values"/> long). False where the channel has no floor this packet: its flag says so, or the packet
    /// ends inside it (then the reader is ended, which is no fault).</summary>
    public bool TryDecode(ref BitReader reader, IReadOnlyList<Codebook> books, Span<int> ys)
    {
        if (!reader.TryReadFlag(out var nonzero) || !nonzero)
        {
            return false;
        }

        var bits = Codebook.Ilog(Range - 1);
        if (!reader.TryRead(bits, out var y0) || !reader.TryRead(bits, out var y1))
        {
            return false;
        }

        ys[0] = (int)y0;
        ys[1] = (int)y1;
        var offset = 2;
        foreach (var c in PartitionClasses)
        {
            var dimensions = ClassDimensions[c];
            var subclassBits = ClassSubclasses[c];
            var mask = (1 << subclassBits) - 1;
            var selector = 0;
            if (subclassBits > 0)
            {
                if (!books[ClassMasterbooks[c]].TryDecode(ref reader, out selector))
                {
                    return false;
                }
            }

            for (var j = 0; j < dimensions; j++)
            {
                var book = SubclassBooks[c][selector & mask];
                selector >>= subclassBits;
                ys[offset + j] = 0;
                if (book >= 0)
                {
                    if (!books[book].TryDecode(ref reader, out var value))
                    {
                        return false;
                    }

                    ys[offset + j] = value;
                }
            }

            offset += dimensions;
        }

        return true;
    }

    /// <summary>Multiplies <paramref name="spectrum"/> (the block's N/2 values) by the curve of
    /// <paramref name="ys"/> (Vorbis I §7.2.4), through <paramref name="fromDb"/> (<see cref="MakeFromDb"/>'s table).
    /// <paramref name="ys"/> is overwritten; <paramref name="used"/> is scratch of <see cref="Values"/> flags. Values corrupt audio gives are kept to the curve's table the way libvorbis'
    /// floor1.c keeps them: each to 15 bits, each point times the multiplier to at most 255.</summary>
    public void Apply(Span<int> ys, Span<bool> used, Span<float> spectrum, ReadOnlySpan<float> fromDb)
    {
        var range = Range;
        used[0] = true;
        used[1] = true;
        for (var i = 2; i < Xs.Length; i++)
        {
            var low = LowNeighbors[i];
            var high = HighNeighbors[i];
            var predicted = RenderPoint(Xs[low], ys[low] & 0x7FFF, Xs[high], ys[high] & 0x7FFF, Xs[i]);
            var value = ys[i];
            var highRoom = range - predicted;
            var lowRoom = predicted;
            var room = (highRoom < lowRoom ? highRoom : lowRoom) * 2;
            if (value != 0)
            {
                used[low] = true;
                used[high] = true;
                used[i] = true;
                if (value >= room)
                {
                    value = highRoom > lowRoom ? value - lowRoom : -1 - (value - highRoom);
                }
                else
                {
                    value = (value & 1) != 0 ? -((value + 1) >> 1) : value >> 1;
                }

                ys[i] = (value + predicted) & 0x7FFF;
            }
            else
            {
                used[i] = false;
                ys[i] = predicted;
            }
        }

        // A point is 15 bits times 1 to 4, never negative: only its top needs keeping to the table.
        var n = spectrum.Length;
        var lx = 0;
        var ly = Math.Min((ys[0] & 0x7FFF) * Multiplier, 255);
        for (var j = 1; j < Sorted.Length; j++)
        {
            var current = Sorted[j];
            if (!used[current])
            {
                continue;
            }

            var hx = Xs[current];
            var hy = Math.Min((ys[current] & 0x7FFF) * Multiplier, 255);
            RenderLine(lx, ly, hx, hy, spectrum, fromDb);
            lx = hx;
            ly = hy;
        }

        var last = fromDb[ly];
        for (var x = lx; x < n; x++)
        {
            spectrum[x] *= last;
        }
    }

    // Vorbis I §9.2.6.
    private static int RenderPoint(int x0, int y0, int x1, int y1, int x)
    {
        var dy = y1 - y0;
        var adx = x1 - x0;
        var offset = Math.Abs(dy) * (x - x0) / adx;
        return dy < 0 ? y0 - offset : y0 + offset;
    }

    // Vorbis I §9.2.7, multiplying the spectrum from x0 up to (not including) x1, within it.
    private static void RenderLine(int x0, int y0, int x1, int y1, Span<float> spectrum, ReadOnlySpan<float> fromDb)
    {
        var n = spectrum.Length;
        var dy = y1 - y0;
        var adx = x1 - x0;
        var ady = Math.Abs(dy);
        var baseStep = dy / adx;
        var sy = dy < 0 ? baseStep - 1 : baseStep + 1;
        ady -= Math.Abs(baseStep) * adx;
        var y = y0;
        var err = 0;
        if (x0 < n)
        {
            spectrum[x0] *= fromDb[y];
        }

        for (var x = x0 + 1; x < x1 && x < n; x++)
        {
            err += ady;
            if (err >= adx)
            {
                err -= adx;
                y += sy;
            }
            else
            {
                y += baseStep;
            }

            spectrum[x] *= fromDb[y];
        }
    }

    /// <summary>Vorbis I §10.1's table, made anew: 0 to 255 stepping by 35/64 dB up to 0 dB at 255. The spec's (and
    /// libvorbis' FLOOR1_fromdB_LOOKUP) values, a few units in the seventh digit off 10^((i − 255)·35/64/20).
    /// <see cref="VorbisSynthesis"/> makes it once per source, so no decode ever initializes it.</summary>
    public static float[] MakeFromDb() => new float[]
    {
        1.0649863e-07f, 1.1341951e-07f, 1.2079015e-07f, 1.2863978e-07f, 1.369995e-07f, 1.459025e-07f, 1.5538409e-07f, 1.6548181e-07f,
        1.7623574e-07f, 1.8768856e-07f, 1.998856e-07f, 2.128753e-07f, 2.2670913e-07f, 2.4144197e-07f, 2.5713223e-07f, 2.7384212e-07f,
        2.9163792e-07f, 3.1059022e-07f, 3.307741e-07f, 3.5226967e-07f, 3.7516213e-07f, 3.995423e-07f, 4.255068e-07f, 4.5315863e-07f,
        4.8260745e-07f, 5.1397e-07f, 5.4737063e-07f, 5.829419e-07f, 6.208247e-07f, 6.611694e-07f, 7.041359e-07f, 7.4989464e-07f,
        7.98627e-07f, 8.505263e-07f, 9.057983e-07f, 9.646621e-07f, 1.0273513e-06f, 1.0941144e-06f, 1.1652161e-06f, 1.2409384e-06f,
        1.3215816e-06f, 1.4074654e-06f, 1.4989305e-06f, 1.5963394e-06f, 1.7000785e-06f, 1.8105592e-06f, 1.9282195e-06f, 2.053526e-06f,
        2.1869757e-06f, 2.3290977e-06f, 2.4804558e-06f, 2.6416496e-06f, 2.813319e-06f, 2.9961443e-06f, 3.1908505e-06f, 3.39821e-06f,
        3.619045e-06f, 3.8542307e-06f, 4.1047006e-06f, 4.371447e-06f, 4.6555283e-06f, 4.958071e-06f, 5.280274e-06f, 5.623416e-06f,
        5.988857e-06f, 6.3780467e-06f, 6.7925284e-06f, 7.2339453e-06f, 7.704048e-06f, 8.2047e-06f, 8.737888e-06f, 9.305725e-06f,
        9.910464e-06f, 1.0554501e-05f, 1.1240392e-05f, 1.1970856e-05f, 1.2748789e-05f, 1.3577278e-05f, 1.4459606e-05f, 1.5399271e-05f,
        1.6400005e-05f, 1.7465769e-05f, 1.8600793e-05f, 1.9809577e-05f, 2.1096914e-05f, 2.2467912e-05f, 2.3928002e-05f, 2.5482977e-05f,
        2.7139005e-05f, 2.890265e-05f, 3.078091e-05f, 3.2781227e-05f, 3.4911533e-05f, 3.718028e-05f, 3.9596467e-05f, 4.2169668e-05f,
        4.491009e-05f, 4.7828602e-05f, 5.0936775e-05f, 5.424693e-05f, 5.7772202e-05f, 6.152657e-05f, 6.552491e-05f, 6.9783084e-05f,
        7.4317984e-05f, 7.914758e-05f, 8.429104e-05f, 8.976875e-05f, 9.560242e-05f, 0.00010181521f, 0.00010843174f, 0.00011547824f,
        0.00012298267f, 0.00013097477f, 0.00013948625f, 0.00014855085f, 0.00015820454f, 0.00016848555f, 0.00017943469f, 0.00019109536f,
        0.00020351382f, 0.0002167393f, 0.00023082423f, 0.00024582449f, 0.00026179955f, 0.00027881275f, 0.00029693157f, 0.00031622787f,
        0.00033677815f, 0.00035866388f, 0.00038197188f, 0.00040679457f, 0.00043323037f, 0.0004613841f, 0.0004913675f, 0.00052329927f,
        0.0005573062f, 0.0005935231f, 0.0006320936f, 0.0006731706f, 0.000716917f, 0.0007635063f, 0.00081312325f, 0.00086596457f,
        0.00092223985f, 0.0009821722f, 0.0010459992f, 0.0011139743f, 0.0011863665f, 0.0012634633f, 0.0013455702f, 0.0014330129f,
        0.0015261382f, 0.0016253153f, 0.0017309374f, 0.0018434235f, 0.0019632196f, 0.0020908006f, 0.0022266726f, 0.0023713743f,
        0.0025254795f, 0.0026895993f, 0.0028643848f, 0.0030505287f, 0.003248769f, 0.0034598925f, 0.0036847359f, 0.0039241905f,
        0.0041792067f, 0.004450795f, 0.004740033f, 0.005048067f, 0.0053761187f, 0.005725489f, 0.0060975635f, 0.0064938175f,
        0.0069158226f, 0.0073652514f, 0.007843887f, 0.008353627f, 0.008896492f, 0.009474637f, 0.010090352f, 0.01074608f,
        0.011444421f, 0.012188144f, 0.012980198f, 0.013823725f, 0.014722068f, 0.015678791f, 0.016697686f, 0.017782796f,
        0.018938422f, 0.020169148f, 0.021479854f, 0.022875736f, 0.02436233f, 0.025945531f, 0.027631618f, 0.029427277f,
        0.031339627f, 0.03337625f, 0.035545226f, 0.037855156f, 0.0403152f, 0.042935107f, 0.045725275f, 0.048696756f,
        0.05186135f, 0.05523159f, 0.05882085f, 0.062643364f, 0.06671428f, 0.07104975f, 0.075666964f, 0.08058423f,
        0.08582105f, 0.09139818f, 0.097337745f, 0.1036633f, 0.11039993f, 0.11757434f, 0.12521498f, 0.13335215f,
        0.14201812f, 0.15124726f, 0.16107617f, 0.1715438f, 0.18269168f, 0.19456401f, 0.20720787f, 0.22067343f,
        0.23501402f, 0.25028655f, 0.26655158f, 0.28387362f, 0.3023213f, 0.32196787f, 0.34289113f, 0.36517414f,
        0.3889052f, 0.41417846f, 0.44109413f, 0.4697589f, 0.50028646f, 0.53279793f, 0.5674221f, 0.6042964f,
        0.64356697f, 0.6853896f, 0.72993004f, 0.777365f, 0.8278826f, 0.88168305f, 0.9389798f, 1.0f,
    };
}
