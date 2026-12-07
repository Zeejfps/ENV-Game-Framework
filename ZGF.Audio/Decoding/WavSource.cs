using System.Buffers.Binary;
using ZGF.Audio.Signal;

namespace ZGF.Audio.Decoding;

/// <summary>How a WAV's samples are stored.</summary>
internal enum WavEncoding
{
    Unsigned8,
    Signed16,
    Signed24,
    Signed32,
    Float32,
    Float64,
}

/// <summary>Opens RIFF/WAVE: every chunk's extent checked against the file and the RIFF chunk, odd sizes padded, unknown
/// chunks skipped, <c>fmt </c> before <c>data</c>. PCM of 8, 16, 24 and 32 bits and IEEE float of 32 and 64, plain or
/// <c>WAVE_FORMAT_EXTENSIBLE</c>; anything else is unsupported.</summary>
internal static class WavSource
{
    private const ushort FormatPcm = 1;
    private const ushort FormatFloat = 3;
    private const ushort FormatExtensible = 0xFFFE;

    // The GUID of a WAVE_FORMAT_EXTENSIBLE subformat, after its first two bytes (the format code).
    private static ReadOnlySpan<byte> SubFormatTail => [0x00, 0x00, 0x00, 0x00, 0x10, 0x00, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71];

    public static AudioSource Open(byte[] bytes, AudioOpenLimits limits, CancellationToken ct)
    {
        var file = bytes.AsSpan();
        if (file.Length < 12)
        {
            throw new AudioFormatException("The file ends inside its RIFF header.");
        }

        // A RIFF size past the file (or 0, or all ones, as streaming writers leave it) is read as reaching the file's end.
        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(file[4..]);
        var riffEnd = (long)riffSize + 8 > file.Length || riffSize < 4 ? file.Length : (int)riffSize + 8;

        Format? format = null;
        var offset = 12;
        var chunks = 0;
        while (offset + 8 <= riffEnd)
        {
            if (++chunks % 4096 == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            var id = file.Slice(offset, 4);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(file[(offset + 4)..]);
            var start = offset + 8;
            var declaredEnd = start + (long)size;
            if (id.SequenceEqual("fmt "u8))
            {
                if (declaredEnd > riffEnd)
                {
                    throw new AudioFormatException("The fmt chunk runs past the file.");
                }

                format = ReadFormat(file.Slice(start, (int)size), limits);
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (format == null)
                {
                    throw new AudioFormatException("The data chunk comes before the fmt chunk.");
                }

                // A data chunk cut short (a recording stopped, a download cut) plays what is there, and says so.
                var end = Math.Min(declaredEnd, riffEnd);
                var length = (int)(end - start);
                var truncated = end < declaredEnd || length % format.BlockAlign != 0;
                return Source(bytes, start, length, truncated, format, limits);
            }

            if (declaredEnd > riffEnd)
            {
                throw new AudioFormatException($"A chunk runs past the file.");
            }

            offset = (int)(declaredEnd + (size & 1));
        }

        throw new AudioFormatException(format == null ? "There is no fmt chunk." : "There is no data chunk.");
    }

    private static AudioSource Source(byte[] bytes, int dataStart, int dataLength, bool truncated, Format format,
        AudioOpenLimits limits)
    {
        var frames = dataLength / format.BlockAlign;
        if (format.Rate.Duration(frames) > limits.Longest)
        {
            throw new AudioLimitException(AudioLimit.Duration, "The sound is too long.");
        }

        var data = new ReadOnlyMemory<byte>(bytes, dataStart, frames * format.BlockAlign);
        return new AudioSource(AudioFormat.Wav, format.Channels, format.Rate, frames, truncated, gapless: !truncated, format.Fold, 0,
            () => new WavDecoder(data, format.Channels, format.Encoding));
    }

    private static Format ReadFormat(ReadOnlySpan<byte> chunk, AudioOpenLimits limits)
    {
        if (chunk.Length < 16)
        {
            throw new AudioFormatException("The fmt chunk is too short.");
        }

        var tag = BinaryPrimitives.ReadUInt16LittleEndian(chunk);
        var channels = BinaryPrimitives.ReadUInt16LittleEndian(chunk[2..]);
        var rate = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
        var blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(chunk[12..]);
        var bits = BinaryPrimitives.ReadUInt16LittleEndian(chunk[14..]);
        var validBits = bits;
        uint? mask = null;

        if (tag == FormatExtensible)
        {
            if (chunk.Length < 40 || BinaryPrimitives.ReadUInt16LittleEndian(chunk[16..]) < 22)
            {
                throw new AudioFormatException("The extensible fmt chunk is too short.");
            }

            validBits = BinaryPrimitives.ReadUInt16LittleEndian(chunk[18..]);
            mask = BinaryPrimitives.ReadUInt32LittleEndian(chunk[20..]);
            if (!chunk.Slice(26, 14).SequenceEqual(SubFormatTail))
            {
                throw new AudioUnsupportedException("WAV with an unknown subformat");
            }

            tag = BinaryPrimitives.ReadUInt16LittleEndian(chunk[24..]);
        }

        if (channels == 0)
        {
            throw new AudioFormatException("The WAV has no channels.");
        }

        if (channels > limits.MostChannels)
        {
            throw new AudioLimitException(AudioLimit.Channels, $"The WAV has {channels} channels.");
        }

        if (!SampleRate.TryOf(rate, out var sampleRate))
        {
            throw new AudioLimitException(AudioLimit.SampleRate, $"The WAV's rate is {rate} Hz.");
        }

        var encoding = EncodingOf(tag, bits);
        if (bits % 8 != 0 || blockAlign != channels * (bits / 8))
        {
            throw new AudioFormatException("The WAV's block alignment doesn't match its channels and depth.");
        }

        if (validBits == 0)
        {
            validBits = bits;
        }

        if (validBits > bits)
        {
            throw new AudioFormatException("The WAV says more bits are valid than it stores.");
        }

        var fold = StereoFold.ForWav(channels, mask) ?? throw new AudioUnsupportedException("WAV with an unknown speaker layout");
        return new Format(channels, sampleRate, blockAlign, encoding, fold);
    }

    private static WavEncoding EncodingOf(ushort tag, ushort bits)
    {
        return (tag, bits) switch
        {
            (FormatPcm, 8) => WavEncoding.Unsigned8,
            (FormatPcm, 16) => WavEncoding.Signed16,
            (FormatPcm, 24) => WavEncoding.Signed24,
            (FormatPcm, 32) => WavEncoding.Signed32,
            (FormatFloat, 32) => WavEncoding.Float32,
            (FormatFloat, 64) => WavEncoding.Float64,
            (FormatPcm or FormatFloat, _) => throw new AudioFormatException($"A WAV of {bits} bits isn't valid."),
            (2, _) or (0x11, _) => throw new AudioUnsupportedException("ADPCM WAV"),
            (6, _) => throw new AudioUnsupportedException("A-law WAV"),
            (7, _) => throw new AudioUnsupportedException("µ-law WAV"),
            (0x55, _) => throw new AudioUnsupportedException("MP3 in WAV"),
            _ => throw new AudioUnsupportedException($"WAV format {tag}"),
        };
    }

    private sealed record Format(int Channels, SampleRate Rate, int BlockAlign, WavEncoding Encoding, StereoFold Fold);
}

/// <summary>Reads a WAV's data region, converting each sample to a float in −1 to 1: a float sample past ±1 is held at
/// ±1 (an infinity too), NaN is 0.</summary>
internal sealed class WavDecoder(ReadOnlyMemory<byte> data, int channels, WavEncoding encoding) : IAudioDecoder
{
    private readonly int _bytesPerSample = encoding switch
    {
        WavEncoding.Unsigned8 => 1,
        WavEncoding.Signed16 => 2,
        WavEncoding.Signed24 => 3,
        WavEncoding.Signed32 or WavEncoding.Float32 => 4,
        WavEncoding.Float64 => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(encoding), encoding, null),
    };

    public int Channels { get; } = channels;

    public long Frames => data.Length / (Channels * _bytesPerSample);

    public long Position { get; private set; }

    public int Read(Span<float> into)
    {
        var frames = (int)Math.Min(into.Length / Channels, Frames - Position);
        if (frames <= 0)
        {
            return 0;
        }

        var frameBytes = Channels * _bytesPerSample;
        var source = data.Span.Slice((int)(Position * frameBytes), frames * frameBytes);
        Convert(source, into[..(frames * Channels)]);
        Position += frames;
        return frames;
    }

    public void Seek(long frame)
    {
        Position = Math.Clamp(frame, 0, Frames);
    }

    private void Convert(ReadOnlySpan<byte> source, Span<float> into)
    {
        switch (encoding)
        {
            case WavEncoding.Unsigned8:
                for (var i = 0; i < into.Length; i++)
                {
                    into[i] = (source[i] - 128) / 128f;
                }

                break;
            case WavEncoding.Signed16:
                for (var i = 0; i < into.Length; i++)
                {
                    into[i] = BinaryPrimitives.ReadInt16LittleEndian(source[(i * 2)..]) / 32768f;
                }

                break;
            case WavEncoding.Signed24:
                for (var i = 0; i < into.Length; i++)
                {
                    var b = i * 3;
                    var value = (source[b] | (source[b + 1] << 8) | (source[b + 2] << 16)) << 8 >> 8;
                    into[i] = value / 8388608f;
                }

                break;
            case WavEncoding.Signed32:
                for (var i = 0; i < into.Length; i++)
                {
                    into[i] = (float)(BinaryPrimitives.ReadInt32LittleEndian(source[(i * 4)..]) / 2147483648.0);
                }

                break;
            case WavEncoding.Float32:
                for (var i = 0; i < into.Length; i++)
                {
                    into[i] = Finite(BinaryPrimitives.ReadSingleLittleEndian(source[(i * 4)..]));
                }

                break;
            case WavEncoding.Float64:
                for (var i = 0; i < into.Length; i++)
                {
                    into[i] = Finite((float)BinaryPrimitives.ReadDoubleLittleEndian(source[(i * 8)..]));
                }

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(encoding), encoding, null);
        }
    }

    private static float Finite(float value)
    {
        return float.IsNaN(value) ? 0f : Math.Clamp(value, -1f, 1f);
    }
}
