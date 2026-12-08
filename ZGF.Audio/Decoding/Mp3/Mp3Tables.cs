namespace ZGF.Audio.Decoding.Mp3;

/// <summary>Layer III's fixed tables: the scalefactor bands of each rate, the scalefactors' sizes, the requantizer's
/// powers, the alias-reduction butterflies, the inverse MDCT's windows and the synthesis filterbank. Built once,
/// never changed.</summary>
internal static class Mp3Tables
{
    public const int LongBands = 22;
    public const int ShortBands = 13;

    // ISO/IEC 11172-3 Table B.8 and 13818-3 Table B.2, and MPEG 2.5's 8 kHz as decoders lay it out, by
    // Mp3Header.BandTable.
    private static ReadOnlySpan<byte> LongWidths =>
    [
        4, 4, 4, 4, 4, 4, 6, 6, 8, 8, 10, 12, 16, 20, 24, 28, 34, 42, 50, 54, 76, 158,
        4, 4, 4, 4, 4, 4, 6, 6, 6, 8, 10, 12, 16, 18, 22, 28, 34, 40, 46, 54, 54, 192,
        4, 4, 4, 4, 4, 4, 6, 6, 8, 10, 12, 16, 20, 24, 30, 38, 46, 56, 68, 84, 102, 26,
        6, 6, 6, 6, 6, 6, 8, 10, 12, 14, 16, 20, 24, 28, 32, 38, 46, 52, 60, 68, 58, 54,
        6, 6, 6, 6, 6, 6, 8, 10, 12, 14, 16, 18, 22, 26, 32, 38, 46, 52, 64, 70, 76, 36,
        6, 6, 6, 6, 6, 6, 8, 10, 12, 14, 16, 20, 24, 28, 32, 38, 46, 52, 60, 68, 58, 54,
        6, 6, 6, 6, 6, 6, 8, 10, 12, 14, 16, 20, 24, 28, 32, 38, 46, 52, 60, 68, 58, 54,
        6, 6, 6, 6, 6, 6, 8, 10, 12, 14, 16, 20, 24, 28, 32, 38, 46, 52, 60, 68, 58, 54,
        12, 12, 12, 12, 12, 12, 16, 20, 24, 28, 32, 40, 48, 56, 64, 76, 90, 2, 2, 2, 2, 2,
    ];

    private static ReadOnlySpan<byte> ShortWidths =>
    [
        4, 4, 4, 4, 6, 8, 10, 12, 14, 18, 22, 30, 56,
        4, 4, 4, 4, 6, 6, 10, 12, 14, 16, 20, 26, 66,
        4, 4, 4, 4, 6, 8, 12, 16, 20, 26, 34, 42, 12,
        4, 4, 4, 6, 6, 8, 10, 14, 18, 26, 32, 42, 18,
        4, 4, 4, 6, 8, 10, 12, 14, 18, 24, 32, 44, 12,
        4, 4, 4, 6, 8, 10, 12, 14, 18, 24, 30, 40, 18,
        4, 4, 4, 6, 8, 10, 12, 14, 18, 24, 30, 40, 18,
        4, 4, 4, 6, 8, 10, 12, 14, 18, 24, 30, 40, 18,
        8, 8, 8, 12, 16, 20, 24, 28, 36, 2, 2, 2, 26,
    ];

    /// <summary>Per band table, where each long band starts: 23 boundaries, the last 576.</summary>
    public static readonly short[] LongBounds = Bounds(LongWidths, LongBands);

    /// <summary>Per band table, where each short band starts within a window: 14 boundaries, the last 192.</summary>
    public static readonly short[] ShortBounds = Bounds(ShortWidths, ShortBands);

    /// <summary>The long band boundary <paramref name="band"/> of <paramref name="table"/>.</summary>
    public static int LongBound(int table, int band) => LongBounds[table * (LongBands + 1) + band];

    public static int ShortBound(int table, int band) => ShortBounds[table * (ShortBands + 1) + band];

    /// <summary>What preflag adds to each long band's scalefactor.</summary>
    public static ReadOnlySpan<byte> Pretab => [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 3, 3, 3, 2, 0];

    /// <summary>MPEG-1's slen1 and slen2 by scalefac_compress.</summary>
    public static ReadOnlySpan<byte> Slen1 => [0, 0, 0, 0, 3, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4];

    public static ReadOnlySpan<byte> Slen2 => [0, 1, 2, 3, 0, 1, 2, 3, 1, 2, 3, 1, 2, 3, 2, 3];

    /// <summary>MPEG-2's nr_of_sfb (13818-3 Table B.3 of §2.4.3.2): [table][long, short, mixed][part].</summary>
    public static ReadOnlySpan<byte> LsfPartitions =>
    [
        6, 5, 5, 5, 9, 9, 9, 9, 6, 9, 9, 9,
        6, 5, 7, 3, 9, 9, 12, 6, 6, 9, 12, 6,
        11, 10, 0, 0, 18, 18, 0, 0, 15, 18, 0, 0,
        7, 7, 7, 0, 12, 12, 12, 0, 6, 15, 12, 0,
        6, 6, 6, 3, 12, 9, 9, 6, 6, 12, 9, 6,
        8, 8, 5, 0, 15, 12, 9, 0, 6, 18, 9, 0,
    ];

    /// <summary>The largest quantized magnitude: 15 and 13 linbits.</summary>
    public const int MostQuantized = 15 + 8191;

    /// <summary>n^(4/3) for every quantized magnitude.</summary>
    public static readonly float[] Pow43 = BuildPow43();

    /// <summary>2^(n/4) for n of 0 to 3.</summary>
    public static readonly float[] QuarterPowers = [1f, 1.18920712f, 1.41421356f, 1.68179283f];

    /// <summary>The alias-reduction butterflies (11172-3 Table B.9): cs and ca for each of 8 pairs.</summary>
    public static readonly float[] AliasCs = BuildAlias(cs: true);

    public static readonly float[] AliasCa = BuildAlias(cs: false);

    /// <summary>The inverse MDCT's windows, 36 values each, for block types 0, 1 and 3 (by type; 2 unused), and the
    /// short window, 12 values.</summary>
    public static readonly float[][] LongWindows = [Window(0), Window(1), [], Window(3)];

    public static readonly float[] ShortWindow = BuildShortWindow();

    /// <summary>cos(π/72 · (2i + 19)(2k + 1)) for the 18 outputs i the long inverse MDCT computes (0 to 8 and 18 to
    /// 26; the rest are their mirrors), 18 inputs k each.</summary>
    public static readonly float[] LongCosines = BuildLongCosines();

    /// <summary>cos(π/24 · (2i + 7)(2k + 1)) for the 6 outputs i the short inverse MDCT computes (0 to 2 and 6 to 8),
    /// 6 inputs k each.</summary>
    public static readonly float[] ShortCosines = BuildShortCosines();

    /// <summary>The synthesis matrix (11172-3 §2.4.3.2, N[i][k] = cos((16 + i)(2k + 1)π/64)) for the rows i of 0 to 15
    /// and 33 to 48, the rest being their mirrors: by input k, its 32 rows' values.</summary>
    public static readonly float[] SynthesisCosines = BuildSynthesisCosines();

    /// <summary>The synthesis window D (11172-3 Table B.3), 512 values.</summary>
    public static readonly float[] SynthesisWindow = BuildSynthesisWindow();

    // Half the window, in units of 2^-16: every value of the standard's table is a whole number of them.
    private static ReadOnlySpan<int> HalfWindow =>
    [
        0, -1, -1, -1, -1, -1, -1, -2, -2, -2, -2, -3, -3, -4, -4, -5, -5, -6, -7, -7, -8, -9, -10, -11, -13, -14, -16,
        -17, -19, -21, -24, -26, -29, -31, -35, -38, -41, -45, -49, -53, -58, -63, -68, -73, -79, -85, -91, -97, -104,
        -111, -117, -125, -132, -139, -147, -154, -161, -169, -176, -183, -190, -196, -202, -208, 213, 218, 222, 225, 227,
        228, 228, 227, 224, 221, 215, 208, 200, 189, 177, 163, 146, 127, 106, 83, 57, 29, -2, -36, -72, -111, -153, -197,
        -244, -294, -347, -401, -459, -519, -581, -645, -711, -779, -848, -919, -991, -1064, -1137, -1210, -1283, -1356,
        -1428, -1498, -1567, -1634, -1698, -1759, -1817, -1870, -1919, -1962, -2001, -2032, -2057, -2075, -2085, -2087,
        -2080, -2063, 2037, 2000, 1952, 1893, 1822, 1739, 1644, 1535, 1414, 1280, 1131, 970, 794, 605, 402, 185, -45, -288,
        -545, -814, -1095, -1388, -1692, -2006, -2330, -2663, -3004, -3351, -3705, -4063, -4425, -4788, -5153, -5517,
        -5879, -6237, -6589, -6935, -7271, -7597, -7910, -8209, -8491, -8755, -8998, -9219, -9416, -9585, -9727, -9838,
        -9916, -9959, -9966, -9935, -9863, -9750, -9592, -9389, -9139, -8840, -8492, -8092, -7640, -7134, 6574, 5959,
        5288, 4561, 3776, 2935, 2037, 1082, 70, -998, -2122, -3300, -4533, -5818, -7154, -8540, -9975, -11455, -12980,
        -14548, -16155, -17799, -19478, -21189, -22929, -24694, -26482, -28289, -30112, -31947, -33791, -35640, -37489,
        -39336, -41176, -43006, -44821, -46617, -48390, -50137, -51853, -53534, -55178, -56778, -58333, -59838, -61289,
        -62684, -64019, -65290, -66494, -67629, -68692, -69679, -70590, -71420, -72169, -72835, -73415, -73908, -74313,
        -74630, -74856, -74992, 75038,
    ];

    private static short[] Bounds(ReadOnlySpan<byte> widths, int bands)
    {
        var tables = widths.Length / bands;
        var bounds = new short[tables * (bands + 1)];
        for (var t = 0; t < tables; t++)
        {
            var at = 0;
            for (var b = 0; b < bands; b++)
            {
                bounds[t * (bands + 1) + b] = (short)at;
                at += widths[t * bands + b];
            }

            bounds[t * (bands + 1) + bands] = (short)at;
        }

        return bounds;
    }

    private static float[] BuildPow43()
    {
        var table = new float[MostQuantized + 1];
        for (var i = 0; i < table.Length; i++)
        {
            table[i] = (float)Math.Pow(i, 4.0 / 3.0);
        }

        return table;
    }

    private static float[] BuildAlias(bool cs)
    {
        ReadOnlySpan<double> c = [-0.6, -0.535, -0.33, -0.185, -0.095, -0.041, -0.0142, -0.0037];
        var table = new float[8];
        for (var i = 0; i < 8; i++)
        {
            var norm = Math.Sqrt(1 + c[i] * c[i]);
            table[i] = (float)(cs ? 1 / norm : c[i] / norm);
        }

        return table;
    }

    private static float[] Window(int blockType)
    {
        var window = new float[36];
        for (var i = 0; i < 36; i++)
        {
            var sine = Math.Sin(Math.PI / 36 * (i + 0.5));
            window[i] = (float)(blockType switch
            {
                0 => sine,
                1 => i < 18 ? sine : i < 24 ? 1 : i < 30 ? Math.Sin(Math.PI / 12 * (i - 18 + 0.5)) : 0,
                3 => i < 6 ? 0 : i < 12 ? Math.Sin(Math.PI / 12 * (i - 6 + 0.5)) : i < 18 ? 1 : sine,
                _ => throw new ArgumentOutOfRangeException(nameof(blockType), blockType, null),
            });
        }

        return window;
    }

    private static float[] BuildShortWindow()
    {
        var window = new float[12];
        for (var i = 0; i < 12; i++)
        {
            window[i] = (float)Math.Sin(Math.PI / 12 * (i + 0.5));
        }

        return window;
    }

    private static float[] BuildLongCosines()
    {
        var table = new float[18 * 18];
        for (var row = 0; row < 18; row++)
        {
            var i = row < 9 ? row : row + 9;
            for (var k = 0; k < 18; k++)
            {
                table[row * 18 + k] = (float)Math.Cos(Math.PI / 72 * (2 * i + 19) * (2 * k + 1));
            }
        }

        return table;
    }

    private static float[] BuildShortCosines()
    {
        var table = new float[6 * 6];
        for (var row = 0; row < 6; row++)
        {
            var i = row < 3 ? row : row + 3;
            for (var k = 0; k < 6; k++)
            {
                table[row * 6 + k] = (float)Math.Cos(Math.PI / 24 * (2 * i + 7) * (2 * k + 1));
            }
        }

        return table;
    }

    private static float[] BuildSynthesisCosines()
    {
        var table = new float[32 * 32];
        for (var row = 0; row < 32; row++)
        {
            var i = row < 16 ? row : row + 17;
            for (var k = 0; k < 32; k++)
            {
                table[k * 32 + row] = (float)Math.Cos((16 + i) * (2 * k + 1) * Math.PI / 64);
            }
        }

        return table;
    }

    private static float[] BuildSynthesisWindow()
    {
        var window = new float[512];
        var half = HalfWindow;
        for (var i = 0; i <= 256; i++)
        {
            var value = half[i] / 65536f;
            window[i] = value;
            if (i != 0)
            {
                window[512 - i] = i % 64 == 0 ? value : -value;
            }
        }

        return window;
    }
}
