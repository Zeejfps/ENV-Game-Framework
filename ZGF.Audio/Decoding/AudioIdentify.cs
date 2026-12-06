using System.Buffers.Binary;

namespace ZGF.Audio.Decoding;

internal enum AudioKind
{
    Unknown,
    Wav,
    Rf64,
    Rifx,
    Mp3,
    Vorbis,
    Opus,
    OtherOgg,
    Flac,
    Mp4,
    Midi,
}

/// <summary>What a file is, from its first bytes alone; its name is never asked.</summary>
internal static class AudioIdentify
{
    public static AudioKind Of(ReadOnlySpan<byte> bytes)
    {
        if (StartsWith(bytes, "RIFF"u8) && bytes.Length >= 12 && bytes.Slice(8, 4).SequenceEqual("WAVE"u8))
        {
            return AudioKind.Wav;
        }

        if (StartsWith(bytes, "RF64"u8) || StartsWith(bytes, "BW64"u8))
        {
            return AudioKind.Rf64;
        }

        if (StartsWith(bytes, "RIFX"u8))
        {
            return AudioKind.Rifx;
        }

        if (StartsWith(bytes, "OggS"u8))
        {
            return OggKind(bytes);
        }

        if (StartsWith(bytes, "fLaC"u8))
        {
            return AudioKind.Flac;
        }

        if (StartsWith(bytes, "MThd"u8))
        {
            return AudioKind.Midi;
        }

        if (bytes.Length >= 8 && bytes.Slice(4, 4).SequenceEqual("ftyp"u8))
        {
            return AudioKind.Mp4;
        }

        if (StartsWith(bytes, "ID3"u8) || IsMpegAudioSync(bytes))
        {
            return AudioKind.Mp3;
        }

        return AudioKind.Unknown;
    }

    private static AudioKind OggKind(ReadOnlySpan<byte> bytes)
    {
        // The first page's first packet names the codec: a page header is 27 bytes and its segment table.
        if (bytes.Length < 27)
        {
            return AudioKind.OtherOgg;
        }

        var segments = bytes[26];
        var start = 27 + segments;
        if (bytes.Length < start + 8)
        {
            return AudioKind.OtherOgg;
        }

        var packet = bytes[start..];
        if (packet[0] == 1 && packet.Length >= 7 && packet.Slice(1, 6).SequenceEqual("vorbis"u8))
        {
            return AudioKind.Vorbis;
        }

        if (packet.Slice(0, 8).SequenceEqual("OpusHead"u8))
        {
            return AudioKind.Opus;
        }

        return AudioKind.OtherOgg;
    }

    private static bool IsMpegAudioSync(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 4)
        {
            return false;
        }

        var header = BinaryPrimitives.ReadUInt32BigEndian(bytes);
        var sync = (header >> 21) == 0x7FF;
        var version = (header >> 19) & 3;
        var layer = (header >> 17) & 3;
        var bitrate = (header >> 12) & 0xF;
        var rate = (header >> 10) & 3;
        return sync && version != 1 && layer != 0 && bitrate != 0xF && rate != 3;
    }

    private static bool StartsWith(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> prefix)
    {
        return bytes.Length >= prefix.Length && bytes[..prefix.Length].SequenceEqual(prefix);
    }
}
