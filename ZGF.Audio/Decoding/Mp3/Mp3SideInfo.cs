namespace ZGF.Audio.Decoding.Mp3;

/// <summary>One granule of one channel as the side information describes it (11172-3 §2.4.1.7, 13818-3 §2.4.1.7),
/// with the Huffman regions worked out.</summary>
internal struct GranuleInfo
{
    public const int Lines = 576;

    public int Part23Length;
    public int BigValues;
    public int GlobalGain;
    public int ScalefacCompress;

    /// <summary>0 for a normal long block; 1 start, 2 short, 3 stop where the window switches.</summary>
    public int BlockType;

    public bool Mixed;
    public int Table0;
    public int Table1;
    public int Table2;
    public int SubblockGain0;
    public int SubblockGain1;
    public int SubblockGain2;

    /// <summary>Where Huffman regions 1 and 2 start, in lines.</summary>
    public int Region1;

    public int Region2;
    public bool Preflag;
    public bool ScalefacScale;
    public bool Count1TableB;

    /// <summary>MPEG-1's scfsi for this channel (granule 1 reuses granule 0's scalefactors in each band group whose
    /// bit is set), high bit the first group.</summary>
    public int Scfsi;

    public readonly int SubblockGain(int window) => window switch
    {
        0 => SubblockGain0,
        1 => SubblockGain1,
        2 => SubblockGain2,
        _ => throw new ArgumentOutOfRangeException(nameof(window), window, null),
    };

    public readonly int TableOf(int region) => region switch
    {
        0 => Table0,
        1 => Table1,
        2 => Table2,
        _ => throw new ArgumentOutOfRangeException(nameof(region), region, null),
    };

    public readonly bool Short => BlockType == 2;
}

/// <summary>Reads a frame's side information.</summary>
internal static class Mp3SideInfo
{
    /// <summary>The longest side information: MPEG-1 stereo.</summary>
    public const int MostBytes = 32;

    /// <summary>Reads the side information at the start of <paramref name="bytes"/> (padded for
    /// <see cref="Mp3Bits"/>) into <paramref name="granules"/>, granule by granule, channel by channel; its
    /// main_data_begin, or −1 where it describes no frame the standard allows (more than 576 big values, or a switched
    /// window of block type 0).</summary>
    public static int Read(ReadOnlySpan<byte> bytes, Mp3Header header, Span<GranuleInfo> granules)
    {
        var bits = new Mp3Bits(bytes, 0);
        var channels = header.Channels;
        var mpeg1 = header.Version == MpegVersion.Mpeg1;
        int mainDataBegin;
        var scfsi = 0;
        if (mpeg1)
        {
            mainDataBegin = (int)bits.Read(9);
            bits.Skip(channels == 1 ? 5 : 3);
            scfsi = (int)bits.Read(4 * channels);
        }
        else
        {
            mainDataBegin = (int)bits.Read(8);
            bits.Skip(channels == 1 ? 1 : 2);
        }

        var table = header.BandTable;
        var valid = true;
        for (var gr = 0; gr < header.Granules; gr++)
        {
            for (var ch = 0; ch < channels; ch++)
            {
                ref var g = ref granules[gr * channels + ch];
                g.Scfsi = mpeg1 ? (scfsi >> (4 * (channels - 1 - ch))) & 15 : 0;
                g.Part23Length = (int)bits.Read(12);
                g.BigValues = (int)bits.Read(9);
                g.GlobalGain = (int)bits.Read(8);
                g.ScalefacCompress = (int)bits.Read(mpeg1 ? 4 : 9);
                valid &= g.BigValues <= GranuleInfo.Lines / 2;
                if (bits.ReadFlag())
                {
                    g.BlockType = (int)bits.Read(2);
                    g.Mixed = bits.ReadFlag();
                    g.Table0 = (int)bits.Read(5);
                    g.Table1 = (int)bits.Read(5);
                    g.Table2 = 0;
                    g.SubblockGain0 = (int)bits.Read(3);
                    g.SubblockGain1 = (int)bits.Read(3);
                    g.SubblockGain2 = (int)bits.Read(3);
                    valid &= g.BlockType != 0;

                    // A switched window's first region ends at short band 3 for a short block, long band 8 else,
                    // and its second runs to the end.
                    g.Region1 = g.BlockType == 2 ? 3 * Mp3Tables.ShortBound(table, 3) : Mp3Tables.LongBound(table, 8);
                    g.Region2 = GranuleInfo.Lines;
                }
                else
                {
                    g.BlockType = 0;
                    g.Mixed = false;
                    g.Table0 = (int)bits.Read(5);
                    g.Table1 = (int)bits.Read(5);
                    g.Table2 = (int)bits.Read(5);
                    var region0Count = (int)bits.Read(4);
                    var region1Count = (int)bits.Read(3);
                    g.Region1 = Mp3Tables.LongBound(table, region0Count + 1);
                    g.Region2 = Mp3Tables.LongBound(table, Math.Min(region0Count + region1Count + 2, Mp3Tables.LongBands));
                }

                g.Preflag = mpeg1 ? bits.ReadFlag() : g.ScalefacCompress >= 500;
                g.ScalefacScale = bits.ReadFlag();
                g.Count1TableB = bits.ReadFlag();
            }
        }

        return valid ? mainDataBegin : -1;
    }
}
