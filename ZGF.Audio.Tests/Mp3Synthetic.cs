using ZGF.Audio.Decoding.Mp3;

namespace ZGF.Audio.Tests;

/// <summary>Writes bits most significant first, as MPEG audio packs them.</summary>
internal sealed class MsbWriter
{
    private readonly List<byte> _bytes = [];

    public int BitCount { get; private set; }

    public MsbWriter Write(long value, int bits)
    {
        for (var i = bits - 1; i >= 0; i--)
        {
            if (BitCount % 8 == 0)
            {
                _bytes.Add(0);
            }

            if (((value >> i) & 1) != 0)
            {
                _bytes[^1] |= (byte)(0x80 >> (BitCount % 8));
            }

            BitCount++;
        }

        return this;
    }

    public MsbWriter Append(MsbWriter other)
    {
        var bytes = other.ToArray();
        for (var i = 0; i < other.BitCount; i++)
        {
            Write((bytes[i / 8] >> (7 - i % 8)) & 1, 1);
        }

        return this;
    }

    public byte[] ToArray() => _bytes.ToArray();
}

/// <summary>Hand-made Layer III streams for the decode paths no LAME fixture takes: intensity stereo in MPEG-1 and in
/// MPEG-2 (both intensity scales, mid/side in the bands below), mixed blocks, every switched block type, and scfsi.
/// Their values are random, coded with the standard's tables; every frame's main data is its own (main_data_begin 0).
/// They keep to what the standard defines, where decoders agree: both channels of a granule have the same block type
/// and mixed flag, and an intensity position is never one decoders read differently (MPEG-1's above 7, which mpg123
/// takes as angles past 90°; MPEG-2's 7, which mpg123 takes as illegal, and its largest, which 13818-3 makes illegal
/// and ffmpeg doesn't), and no MPEG-2 mixed block is intensity coded (mpg123 finds its positions where MPEG-1 lays
/// them out). make-fixtures.sh writes them to Fixtures/Mp3 (through <see cref="Mp3SyntheticTests"/>) and
/// has mpg123 decode them for the reference.</summary>
internal static class Mp3Synthetic
{
    public static IReadOnlyList<string> Names => ["synthetic-intensity-mpeg1", "synthetic-intensity-mpeg2",
        "synthetic-blocks-mpeg1", "synthetic-blocks-mpeg2"];

    public static byte[] Make(string name) => name switch
    {
        "synthetic-intensity-mpeg1" => Stream(MpegVersion.Mpeg1, intensity: true, switched: false, seed: 1),
        "synthetic-intensity-mpeg2" => Stream(MpegVersion.Mpeg2, intensity: true, switched: true, seed: 2),
        "synthetic-blocks-mpeg1" => Stream(MpegVersion.Mpeg1, intensity: true, switched: true, seed: 3),
        "synthetic-blocks-mpeg2" => Stream(MpegVersion.Mpeg2, intensity: false, switched: true, seed: 4),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No such synthetic stream."),
    };

    private const int Frames = 24;

    // Joint stereo at the version's 32 kHz-family rate (rate index 2: 32 kHz, 16 kHz) and its top bitrate, so every
    // frame has room for its four or two granules.
    /// <summary>A stream of long blocks, intensity coded and not mid/side, whose right channel has no values and whose
    /// every intensity position is illegal (MPEG-1's 7; MPEG-2's largest of its width) where <paramref name="illegal"/>,
    /// 0 else.</summary>
    public static byte[] Positions(MpegVersion version, bool illegal) =>
        Stream(version, intensity: true, switched: false, seed: 5, positions: illegal ? Position.Illegal : Position.Zero);

    private enum Position
    {
        Random,
        Zero,
        Illegal,
    }

    private static byte[] Stream(MpegVersion version, bool intensity, bool switched, int seed, Position positions = Position.Random)
    {
        var random = new Random(seed);
        var mpeg1 = version == MpegVersion.Mpeg1;
        var file = new List<byte>();
        for (var f = 0; f < Frames; f++)
        {
            var modeExtension = positions != Position.Random ? 1 : (intensity && random.Next(4) > 0 ? 1 : 0) | (random.Next(2) == 0 ? 2 : 0);
            var header = new Mp3Header(version, Protected: false, Kilobits: mpeg1 ? 320 : 160, RateIndex: 2, Padding: false,
                Mp3ChannelMode.JointStereo, modeExtension);
            file.AddRange(Frame(header, switched, positions, random));
        }

        return [.. file];
    }

    private sealed class Granule
    {
        public int BlockType;
        public bool Mixed;
        public readonly int[] Tables = new int[3];
        public int Region0;
        public int Region1;
        public int GlobalGain;
        public int ScalefacCompress;
        public readonly int[] SubblockGain = new int[3];
        public bool Preflag;
        public bool ScalefacScale;
        public bool Count1B;
        public int Scfsi;
        public int BigValues;
        public MsbWriter Main = new();
    }

    private static byte[] Frame(Mp3Header header, bool switched, Position positions, Random random)
    {
        var mpeg1 = header.Version == MpegVersion.Mpeg1;
        var budget = header.MainDataBytes * 8 / (header.Granules * 2);
        var granules = new Granule[header.Granules * 2];
        var shortInGranule0 = new bool[2];
        for (var gr = 0; gr < header.Granules; gr++)
        {
            // Intensity stereo leaves the right channel's top empty: its values stop at a line of their own.
            var rightEnd = positions != Position.Random ? 0 : header.Intensity ? random.Next(0, 300) : 576;
            var shared = switched && random.Next(2) == 0 ? random.Next(1, 4) : 0;
            var mixed = shared == 2 && random.Next(2) == 0 && (header.Version == MpegVersion.Mpeg1 || !header.Intensity);
            for (var ch = 0; ch < 2; ch++)
            {
                Granule granule;
                var lines = ch == 1 ? rightEnd : 576;
                do
                {
                    granule = Make(header, gr, ch, shared, mixed, lines, gr == 1 && !shortInGranule0[ch], positions, random);
                    lines = lines * 2 / 3;
                }
                while (granule.Main.BitCount > budget);

                shortInGranule0[ch] |= gr == 0 && granule.BlockType == 2;
                granules[gr * 2 + ch] = granule;
            }
        }

        var side = new MsbWriter();
        side.Write(0, mpeg1 ? 9 : 8).Write(0, mpeg1 ? 3 : 2);
        if (mpeg1)
        {
            side.Write(granules[2].Scfsi, 4).Write(granules[3].Scfsi, 4);
        }

        foreach (var g in granules)
        {
            side.Write(g.Main.BitCount, 12).Write(g.BigValues, 9).Write(g.GlobalGain, 8).Write(g.ScalefacCompress, mpeg1 ? 4 : 9);
            if (g.BlockType != 0)
            {
                side.Write(1, 1).Write(g.BlockType, 2).Write(g.Mixed ? 1 : 0, 1).Write(g.Tables[0], 5).Write(g.Tables[1], 5)
                    .Write(g.SubblockGain[0], 3).Write(g.SubblockGain[1], 3).Write(g.SubblockGain[2], 3);
            }
            else
            {
                side.Write(0, 1).Write(g.Tables[0], 5).Write(g.Tables[1], 5).Write(g.Tables[2], 5).Write(g.Region0, 4)
                    .Write(g.Region1, 3);
            }

            if (mpeg1)
            {
                side.Write(g.Preflag ? 1 : 0, 1);
            }

            side.Write(g.ScalefacScale ? 1 : 0, 1).Write(g.Count1B ? 1 : 0, 1);
        }

        var main = new MsbWriter();
        foreach (var g in granules)
        {
            main.Append(g.Main);
        }

        var frame = new byte[header.FrameBytes];
        var word = 0xFFE0_0000u | (uint)(header.Version switch { MpegVersion.Mpeg1 => 3, MpegVersion.Mpeg2 => 2, _ => 0 }) << 19 |
                   1u << 17 | 1u << 16 | 14u << 12 | (uint)header.RateIndex << 10 |
                   (uint)header.Mode << 6 | (uint)header.ModeExtension << 4;
        frame[0] = (byte)(word >> 24);
        frame[1] = (byte)(word >> 16);
        frame[2] = (byte)(word >> 8);
        frame[3] = (byte)word;
        side.ToArray().CopyTo(frame, 4);
        main.ToArray().CopyTo(frame, header.MainDataOffset);
        return frame;
    }

    // One granule of one channel: its side information and its main data, values only below `lines`.
    private static Granule Make(Mp3Header header, int gr, int ch, int blockType, bool mixed, int lines, bool scfsiAllowed,
        Position positions, Random random)
    {
        var mpeg1 = header.Version == MpegVersion.Mpeg1;
        var intensityRight = header.Intensity && ch == 1;
        var g = new Granule
        {
            BlockType = blockType,
            Mixed = mixed,
            GlobalGain = random.Next(165, 190),
            Preflag = mpeg1 && blockType != 2 && random.Next(3) == 0,
            ScalefacScale = random.Next(2) == 0,
            Count1B = random.Next(2) == 0,
        };
        for (var w = 0; w < 3; w++)
        {
            g.SubblockGain[w] = random.Next(4);
        }

        // Tables of every size, some with linbits; never 4 or 14, which no encoder may select.
        int[] choices = [0, 1, 2, 3, 5, 6, 7, 8, 9, 10, 11, 12, 13, 15, 16, 17, 18, 24, 25];
        for (var r = 0; r < 3; r++)
        {
            g.Tables[r] = choices[random.Next(choices.Length)];
        }

        var table = header.BandTable;
        int region1, region2;
        if (blockType != 0)
        {
            g.Tables[2] = 0;
            region1 = blockType == 2 ? 3 * Mp3Tables.ShortBound(table, 3) : Mp3Tables.LongBound(table, 8);
            region2 = 576;
        }
        else
        {
            g.Region0 = random.Next(16);
            g.Region1 = random.Next(8);
            region1 = Mp3Tables.LongBound(table, g.Region0 + 1);
            region2 = Mp3Tables.LongBound(table, Math.Min(g.Region0 + g.Region1 + 2, 22));
        }

        // Big values to an even line, then quadruples, every value zero from `lines` on.
        var bigLines = Math.Min(random.Next(0, 160) * 2, lines / 2 * 2);
        var quadLines = Math.Min(random.Next(0, 30) * 4, (Math.Max(0, lines - bigLines)) / 4 * 4);
        g.BigValues = bigLines / 2;
        var values = new int[576];
        for (var i = 0; i < bigLines; i++)
        {
            var select = g.Tables[i < region1 ? 0 : i < region2 ? 1 : 2];
            int linbits = Mp3Huffman.Linbits[select];
            var most = select == 0 ? 0 : linbits > 0 ? 15 + Math.Min((1 << linbits) - 1, 40) : Mp3Huffman.Code(select).Size - 1;
            values[i] = random.Next(4) == 0 ? 0 : random.Next(0, most + 1) * (random.Next(2) == 0 ? 1 : -1);
        }

        for (var i = bigLines; i < bigLines + quadLines; i++)
        {
            values[i] = random.Next(3) - 1;
        }

        var main = g.Main;
        if (mpeg1)
        {
            g.ScalefacCompress = intensityRight ? positions == Position.Random ? random.Next(12, 16) : 15 : random.Next(16);
            g.Scfsi = scfsiAllowed && blockType != 2 ? random.Next(16) : 0;
            WriteScalefactors(main, g, gr, intensityRight ? positions : null, random);
        }
        else
        {
            // 86 is intensity's table 3 with every width 1: each position 0 or its largest.
            g.ScalefacCompress = intensityRight && positions != Position.Random ? 86 : random.Next(512);
            WriteLsfScalefactors(main, g, intensityRight ? positions : null, random);
        }

        for (var i = 0; i < bigLines; i += 2)
        {
            var select = g.Tables[i < region1 ? 0 : i < region2 ? 1 : 2];
            if (select == 0)
            {
                continue;
            }

            var (codes, lengths, size) = Mp3Huffman.Code(select);
            int linbits = Mp3Huffman.Linbits[select];
            var x = Math.Abs(values[i]);
            var y = Math.Abs(values[i + 1]);
            var cx = Math.Min(x, 15);
            var cy = Math.Min(y, 15);
            var index = cx * size + cy;
            main.Write(codes[index], lengths[index]);
            WriteRest(main, values[i], x, cx, linbits);
            WriteRest(main, values[i + 1], y, cy, linbits);
        }

        for (var i = bigLines; i < bigLines + quadLines; i += 4)
        {
            var quad = 0;
            for (var j = 0; j < 4; j++)
            {
                quad = (quad << 1) | (values[i + j] != 0 ? 1 : 0);
            }

            if (g.Count1B)
            {
                main.Write(15 - quad, 4);
            }
            else
            {
                main.Write(Mp3Huffman.QuadACodes[quad], Mp3Huffman.QuadALengths[quad]);
            }

            for (var j = 0; j < 4; j++)
            {
                if (values[i + j] != 0)
                {
                    main.Write(values[i + j] < 0 ? 1 : 0, 1);
                }
            }
        }

        return g;
    }

    private static void WriteRest(MsbWriter main, int value, int magnitude, int coded, int linbits)
    {
        if (linbits > 0 && coded == 15)
        {
            main.Write(magnitude - 15, linbits);
        }

        if (magnitude != 0)
        {
            main.Write(value < 0 ? 1 : 0, 1);
        }
    }

    private static void WriteScalefactors(MsbWriter main, Granule g, int gr, Position? positions, Random random)
    {
        int slen1 = Mp3Tables.Slen1[g.ScalefacCompress];
        int slen2 = Mp3Tables.Slen2[g.ScalefacCompress];
        void Values(int count, int slen)
        {
            for (var i = 0; i < count; i++)
            {
                main.Write(positions switch
                {
                    null => random.Next(1 << slen),
                    Position.Random => random.Next(Math.Min(8, 1 << slen)),
                    Position.Zero => 0,
                    Position.Illegal => 7,
                    _ => throw new ArgumentOutOfRangeException(nameof(positions), positions, null),
                }, slen);
            }
        }

        if (g.BlockType == 2)
        {
            if (g.Mixed)
            {
                Values(8, slen1);
                Values(3 * 3, slen1);
            }
            else
            {
                Values(6 * 3, slen1);
            }

            Values(6 * 3, slen2);
            return;
        }

        int[] groups = [6, 5, 5, 5];
        for (var group = 0; group < 4; group++)
        {
            if (gr == 1 && (g.Scfsi & (8 >> group)) != 0)
            {
                continue;
            }

            Values(groups[group], group < 2 ? slen1 : slen2);
        }
    }

    // 13818-3 §2.4.3.2's partitions of scalefactors, as Mp3Decoder reads them.
    private static void WriteLsfScalefactors(MsbWriter main, Granule g, Position? positions, Random random)
    {
        var compress = g.ScalefacCompress;
        int table;
        int[] slen;
        if (positions != null)
        {
            compress >>= 1;
            (table, slen) = compress < 180 ? (3, new[] { compress / 36, compress % 36 / 6, compress % 6, 0 })
                : compress < 244 ? (4, new[] { (compress - 180) >> 4, ((compress - 180) >> 2) & 3, (compress - 180) & 3, 0 })
                : (5, new[] { (compress - 244) / 3, (compress - 244) % 3, 0, 0 });
        }
        else
        {
            (table, slen) = compress < 400 ? (0, new[] { (compress >> 4) / 5, (compress >> 4) % 5, (compress & 15) >> 2, compress & 3 })
                : compress < 500 ? (1, new[] { ((compress - 400) >> 2) / 5, ((compress - 400) >> 2) % 5, (compress - 400) & 3, 0 })
                : (2, new[] { (compress - 500) / 3, (compress - 500) % 3, 0, 0 });
        }

        var layout = g.BlockType == 2 ? g.Mixed ? 2 : 1 : 0;
        for (var part = 0; part < 4; part++)
        {
            var width = slen[part];
            for (var n = 0; n < Mp3Tables.LsfPartitions[(table * 3 + layout) * 4 + part]; n++)
            {
                var value = positions switch
                {
                    Position.Zero => 0,
                    Position.Illegal => (1 << width) - 1,
                    _ => random.Next(1 << width),
                };
                while (positions == Position.Random && width > 0 && (value == 7 || value == (1 << width) - 1))
                {
                    value = random.Next(1 << width);
                }

                main.Write(value, width);
            }
        }
    }
}
