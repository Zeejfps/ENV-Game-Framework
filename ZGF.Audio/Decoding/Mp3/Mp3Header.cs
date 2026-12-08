using System.Buffers.Binary;

namespace ZGF.Audio.Decoding.Mp3;

internal enum MpegVersion
{
    Mpeg1,
    Mpeg2,
    Mpeg25,
}

internal enum Mp3ChannelMode
{
    Stereo,
    JointStereo,
    DualChannel,
    Mono,
}

/// <summary>What four bytes are as the start of an MPEG audio frame. Only <see cref="LayerThree"/> comes with a
/// header.</summary>
internal enum HeaderKind
{
    None,
    LayerOne,
    LayerTwo,

    /// <summary>Layer III whose bitrate the header doesn't give: its frames' sizes can't be read from it.</summary>
    FreeFormat,
    LayerThree,
}

/// <summary>An MPEG-1, 2 or 2.5 Layer III frame header (ISO/IEC 11172-3 §2.4.2.3, 13818-3 §2.4.2.3).</summary>
internal readonly record struct Mp3Header(
    MpegVersion Version,
    bool Protected,
    int Kilobits,
    int RateIndex,
    bool Padding,
    Mp3ChannelMode Mode,
    int ModeExtension)
{
    public const int Bytes = 4;

    // Arrays, not span literals: a span of a wider type than byte allocates on each read where the JIT doesn't optimize.
    private static readonly short[] Mpeg1Kilobits = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
    private static readonly short[] Mpeg2Kilobits = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
    private static readonly int[] Mpeg1Rates = [44_100, 48_000, 32_000];

    /// <summary>Reads the header at the start of <paramref name="bytes"/>; <paramref name="header"/> is set only for
    /// <see cref="HeaderKind.LayerThree"/>.</summary>
    public static HeaderKind TryRead(ReadOnlySpan<byte> bytes, out Mp3Header header)
    {
        header = default;
        if (bytes.Length < Bytes)
        {
            return HeaderKind.None;
        }

        var word = BinaryPrimitives.ReadUInt32BigEndian(bytes);
        if (word >> 21 != 0x7FF)
        {
            return HeaderKind.None;
        }

        var versionBits = (word >> 19) & 3;
        var layerBits = (word >> 17) & 3;
        var bitrateIndex = (int)((word >> 12) & 15);
        var rateIndex = (int)((word >> 10) & 3);
        if (versionBits == 1 || layerBits == 0 || bitrateIndex == 15 || rateIndex == 3)
        {
            return HeaderKind.None;
        }

        switch (layerBits)
        {
            case 3:
                return HeaderKind.LayerOne;
            case 2:
                return HeaderKind.LayerTwo;
        }

        if (bitrateIndex == 0)
        {
            return HeaderKind.FreeFormat;
        }

        var version = versionBits switch
        {
            3 => MpegVersion.Mpeg1,
            2 => MpegVersion.Mpeg2,
            _ => MpegVersion.Mpeg25,
        };
        var kilobits = version == MpegVersion.Mpeg1 ? Mpeg1Kilobits[bitrateIndex] : Mpeg2Kilobits[bitrateIndex];
        var mode = (Mp3ChannelMode)((word >> 6) & 3);
        header = new Mp3Header(version, Protected: ((word >> 16) & 1) == 0, kilobits, rateIndex, Padding: ((word >> 9) & 1) != 0,
            mode, (int)((word >> 4) & 3));
        return header.MainDataBytes < 0 ? HeaderKind.None : HeaderKind.LayerThree;
    }

    public int Hertz => Version switch
    {
        MpegVersion.Mpeg1 => Mpeg1Rates[RateIndex],
        MpegVersion.Mpeg2 => Mpeg1Rates[RateIndex] / 2,
        MpegVersion.Mpeg25 => Mpeg1Rates[RateIndex] / 4,
        _ => throw new ArgumentOutOfRangeException(nameof(Version), Version, null),
    };

    public int Channels => Mode == Mp3ChannelMode.Mono ? 1 : 2;

    /// <summary>Granules of 576 samples a frame: two in MPEG-1, one in MPEG-2 and 2.5.</summary>
    public int Granules => Version == MpegVersion.Mpeg1 ? 2 : 1;

    public int SamplesPerFrame => GranuleInfo.Lines * Granules;

    public int FrameBytes => (Version == MpegVersion.Mpeg1 ? 144_000 : 72_000) * Kilobits / Hertz + (Padding ? 1 : 0);

    public int SideInfoBytes => Version == MpegVersion.Mpeg1 ? (Channels == 1 ? 17 : 32) : (Channels == 1 ? 9 : 17);

    /// <summary>Where the side information starts in the frame: after the header and its CRC, if it has one.</summary>
    public int SideInfoOffset => Bytes + (Protected ? 2 : 0);

    public int MainDataOffset => SideInfoOffset + SideInfoBytes;

    /// <summary>The bytes of main data the frame carries in its own slot.</summary>
    public int MainDataBytes => FrameBytes - MainDataOffset;

    /// <summary>The scalefactor band layout: 44.1, 48, 32, 22.05, 24, 16, 11.025, 12 and 8 kHz in turn.</summary>
    public int BandTable => (int)Version * 3 + RateIndex;

    public bool MidSide => Mode == Mp3ChannelMode.JointStereo && (ModeExtension & 2) != 0;

    public bool Intensity => Mode == Mp3ChannelMode.JointStereo && (ModeExtension & 1) != 0;

    /// <summary>Whether a frame with this header can follow one with <paramref name="first"/> in one stream: same
    /// version, rate and channel count (bitrate, padding and stereo coding may change frame to frame).</summary>
    public bool Continues(Mp3Header first) =>
        Version == first.Version && RateIndex == first.RateIndex && Channels == first.Channels;
}
