using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;

namespace ZGF.Audio.Decoding.Mp3;

/// <summary>One voice's way through an MP3 source (ISO/IEC 11172-3 and 13818-3 Layer III): frames decoded one at a
/// time through the bit reservoir, trimmed to the source's frames. A frame whose CRC fails, whose side information
/// is impossible or whose main data isn't all there decodes as silence of its own length, its neighbours' overlap
/// still fading through it. Allocates only when built; used by one thread at a time.</summary>
internal sealed class Mp3Decoder : IAudioDecoder
{
    // A frame's main data begins at most 511 bytes back, so that is all of the reservoir that is ever kept.
    private const int ReservoirKept = 511;

    // The largest frame: 320 kb/s at 32 kHz (MPEG-1) or 160 kb/s at 8 kHz (MPEG 2.5), padded.
    private const int MostFrameBytes = 1441;

    // Zeros after the main data: scalefactors read at most 180 bits and a pair of big values 47, and the reader takes a
    // word at a time, so a read begun before a granule's end stays within them.
    private const int MainPadding = 32;

    private const int Lines = GranuleInfo.Lines;
    private const int Subbands = 32;
    private const int SubbandLines = 18;

    // Where short-block scalefactors start in a channel's scalefactors: after the 22 long bands, 3 a band.
    private const int ShortScalefactors = Mp3Tables.LongBands;
    private const int ScalefactorCount = Mp3Tables.LongBands + 3 * Mp3Tables.ShortBands;

    private const float InverseRoot2 = 0.70710678f;

    private readonly byte[] _file;
    private readonly Mp3Stream _stream;

    // The shared tables, held from construction so they are built then, not in the first read.
    private readonly HuffmanTable?[] _bigValues = Mp3Huffman.BigValues;
    private readonly HuffmanTable _quadA = Mp3Huffman.QuadA;
    private readonly float[] _pow43 = Mp3Tables.Pow43;
    private readonly byte[] _main = new byte[ReservoirKept + MostFrameBytes + MainPadding];
    private readonly byte[] _side = new byte[Mp3SideInfo.MostBytes + Mp3Bits.Padding];
    private readonly GranuleInfo[] _granules = new GranuleInfo[4];
    private readonly int[] _quantized = new int[Lines];
    private readonly float[][] _spectra;
    private readonly int[][] _scalefactors;
    private readonly bool[] _illegal = new bool[ScalefactorCount];
    private readonly int[] _nonzero;
    private readonly float[][] _overlap;
    private readonly float[][] _synthesis;
    private readonly int[] _synthesisAt;
    private readonly float[] _imdct = new float[36];
    private readonly float[] _rows = new float[Subbands];
    private readonly float[] _reorder = new float[Lines];
    private readonly float[] _pending;

    private int _held;
    private int _nextFrame;
    private int _pendingStart;
    private int _pendingCount;

    // The decoded sample of _pending's first frame (or of the next to come, when it is empty).
    private long _decodedNext;

    public Mp3Decoder(byte[] file, Mp3Stream stream)
    {
        _file = file;
        _stream = stream;
        var channels = stream.First.Channels;
        _spectra = Arrays<float>(channels, Lines);
        _scalefactors = Arrays<int>(channels, ScalefactorCount);
        _nonzero = new int[channels];
        _overlap = Arrays<float>(channels, Lines);
        _synthesis = Arrays<float>(channels, 2048);
        _synthesisAt = new int[channels];
        _pending = new float[stream.SamplesPerFrame * channels];
        Seek(0);
    }

    /// <summary>The memory one decoder of a source of <paramref name="channels"/> holds: what the constructor
    /// allocates, array by array.</summary>
    public static long BytesFor(int channels, int samplesPerFrame)
    {
        var fixedArrays = Bytes(ReservoirKept + MostFrameBytes + MainPadding, sizeof(byte)) +
                          Bytes(Mp3SideInfo.MostBytes + Mp3Bits.Padding, sizeof(byte)) +
                          Bytes(4, System.Runtime.CompilerServices.Unsafe.SizeOf<GranuleInfo>()) +
                          Bytes(Lines, sizeof(int)) + Bytes(ScalefactorCount, sizeof(bool)) + Bytes(36, sizeof(float)) +
                          Bytes(Subbands, sizeof(float)) + Bytes(Lines, sizeof(float));
        var perChannel = 3 * Bytes(channels, IntPtr.Size) + 2 * Bytes(channels, sizeof(int)) +
                         channels * (2 * Bytes(Lines, sizeof(float)) + Bytes(ScalefactorCount, sizeof(int)) + Bytes(2048, sizeof(float)));
        var pending = Bytes((long)samplesPerFrame * channels, sizeof(float));
        return 3 * SourceBudget.ObjectBytes + fixedArrays + perChannel + pending;
    }

    private static long Bytes(long count, int size) => SourceBudget.ArrayOverhead + (count * size + 7) / 8 * 8;

    public int Channels => _stream.First.Channels;

    public long Frames => _stream.Frames;

    public long Position { get; private set; }

    /// <summary>How many frames it has decoded since it was made: what a seek costs, for the tests.</summary>
    internal long FramesDecoded { get; private set; }

    /// <summary>Reads as <see cref="ReadUnclamped"/> does, then makes each sample finite and within −1 to 1.</summary>
    public int Read(Span<float> into)
    {
        var read = ReadUnclamped(into);
        foreach (ref var value in into[..(read * Channels)])
        {
            value = float.IsNaN(value) ? 0f : Math.Clamp(value, -1f, 1f);
        }

        return read;
    }

    /// <summary>Reads as the synthesis gives samples, past ±1 where the stream puts them: what mpg123's float output
    /// gives, for the reference comparisons.</summary>
    internal int ReadUnclamped(Span<float> into)
    {
        var channels = Channels;
        var wanted = (int)Math.Min(into.Length / channels, Frames - Position);
        var written = 0;
        while (written < wanted)
        {
            if (_pendingCount == 0)
            {
                DecodeFrame(_nextFrame++);
                continue;
            }

            // Samples before the position (the decoder's and encoder's delay, or a seek's run-up) are dropped.
            var ahead = _stream.Start + Position - _decodedNext;
            if (ahead > 0)
            {
                Consume((int)Math.Min(_pendingCount, ahead));
                continue;
            }

            var count = Math.Min(_pendingCount, wanted - written);
            _pending.AsSpan(_pendingStart * channels, count * channels).CopyTo(into.Slice(written * channels, count * channels));
            Consume(count);
            Position += count;
            written += count;
        }

        return written;
    }

    /// <summary>Moves to <paramref name="frame"/>: decoding starts at the earliest frame whose granules the target's
    /// output depends on (the one before it in MPEG-1, two before in MPEG-2 and 2.5, whose granules are half as long),
    /// with the reservoir filled from the frames before that as reading from the start would have it.</summary>
    public void Seek(long frame)
    {
        Position = Math.Clamp(frame, 0, Frames);
        var spf = _stream.SamplesPerFrame;
        var target = (int)((_stream.Start + Position) / spf);
        var from = Math.Max(0, target - (_stream.First.Granules == 2 ? 1 : 2));

        foreach (var overlap in _overlap)
        {
            Array.Clear(overlap);
        }

        foreach (var synthesis in _synthesis)
        {
            Array.Clear(synthesis);
        }

        Array.Clear(_synthesisAt);
        _held = 0;
        Prime(Math.Min(from, _stream.FrameCount));
        _nextFrame = from;
        _decodedNext = (long)from * spf;
        _pendingStart = 0;
        _pendingCount = 0;
    }

    // Fills the reservoir with the main data of the frames before `frame`, back until it holds all it would hold had
    // every frame from the start been read.
    private void Prime(int frame)
    {
        var first = frame;
        var bytes = 0;
        while (first > 0 && bytes < ReservoirKept)
        {
            first--;
            bytes += _stream.Index[first].MainDataBytes;
        }

        for (var i = first; i < frame; i++)
        {
            var entry = _stream.Index[i];
            var header = HeaderAt(entry);
            _file.AsSpan(entry.Offset + header.MainDataOffset, entry.MainDataBytes).CopyTo(_main.AsSpan(_held));
            _held += entry.MainDataBytes;
        }

        Keep(_held);
    }

    private void Consume(int frames)
    {
        _pendingStart += frames;
        _pendingCount -= frames;
        _decodedNext += frames;
        if (_pendingCount == 0)
        {
            _pendingStart = 0;
        }
    }

    private Mp3Header HeaderAt(Mp3Frame entry)
    {
        // The index holds only frames whose headers were read as Layer III when it was made.
        if (Mp3Header.TryRead(_file.AsSpan(entry.Offset), out var header) != HeaderKind.LayerThree)
        {
            throw new InvalidOperationException("An indexed MP3 frame has no Layer III header.");
        }

        return header;
    }

    // Keeps the last of the `total` bytes of main data held as the reservoir.
    private void Keep(int total)
    {
        var keep = Math.Min(total, ReservoirKept);
        _main.AsSpan(total - keep, keep).CopyTo(_main);
        _held = keep;
    }

    // Decodes frame `index` into _pending; past the last frame, a frame of silence that flushes the filters.
    private void DecodeFrame(int index)
    {
        FramesDecoded++;
        var first = _stream.First;
        var channels = first.Channels;
        _pendingStart = 0;
        _pendingCount = first.SamplesPerFrame;
        if (index >= _stream.FrameCount)
        {
            for (var gr = 0; gr < first.Granules; gr++)
            {
                for (var ch = 0; ch < channels; ch++)
                {
                    Array.Clear(_spectra[ch]);
                    _nonzero[ch] = 0;
                    Synthesize(ch, default, first.BandTable, gr);
                }
            }

            return;
        }

        var entry = _stream.Index[index];
        var header = HeaderAt(entry);
        var frame = _file.AsSpan(entry.Offset, header.FrameBytes);
        frame.Slice(header.SideInfoOffset, header.SideInfoBytes).CopyTo(_side);
        _side.AsSpan(header.SideInfoBytes).Clear();
        var mainDataBegin = Mp3SideInfo.Read(_side, header, _granules);
        var whole = (!header.Protected || CrcHolds(frame, header)) && mainDataBegin >= 0 && mainDataBegin <= _held;

        var start = _held - mainDataBegin;
        frame.Slice(header.MainDataOffset, header.MainDataBytes).CopyTo(_main.AsSpan(_held));
        var total = _held + header.MainDataBytes;
        _main.AsSpan(total, MainPadding).Clear();

        var bits = 0L;
        for (var i = 0; i < header.Granules * channels; i++)
        {
            bits += _granules[i].Part23Length;
        }

        whole &= (long)start * 8 + bits <= (long)total * 8;
        if (whole)
        {
            foreach (var scalefactors in _scalefactors)
            {
                Array.Clear(scalefactors);
            }
        }

        var position = whole ? start * 8 : 0;
        for (var gr = 0; gr < header.Granules; gr++)
        {
            for (var ch = 0; ch < channels; ch++)
            {
                ref var granule = ref _granules[gr * channels + ch];
                if (whole)
                {
                    DecodeGranule(ref granule, header, gr, ch, position);
                    position += granule.Part23Length;
                }
                else
                {
                    Array.Clear(_spectra[ch]);
                    _nonzero[ch] = 0;
                }
            }

            if (whole && channels == 2)
            {
                Stereo(header, _granules[gr * 2 + 1]);
            }

            for (var ch = 0; ch < channels; ch++)
            {
                Synthesize(ch, whole ? _granules[gr * channels + ch] : default, header.BandTable, gr);
            }
        }

        Keep(total);
    }

    // CRC-16 (polynomial 0x8005, from all ones) of the header's last two bytes and the side information (§2.4.3.1).
    private static bool CrcHolds(ReadOnlySpan<byte> frame, Mp3Header header)
    {
        var crc = 0xFFFF;
        crc = Crc16(crc, frame.Slice(2, 2));
        crc = Crc16(crc, frame.Slice(header.SideInfoOffset, header.SideInfoBytes));
        return crc == BinaryPrimitives.ReadUInt16BigEndian(frame[4..]);
    }

    private static int Crc16(int crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
        {
            for (var bit = 7; bit >= 0; bit--)
            {
                var top = ((crc >> 15) ^ (b >> bit)) & 1;
                crc = (crc << 1) & 0xFFFF;
                if (top != 0)
                {
                    crc ^= 0x8005;
                }
            }
        }

        return crc;
    }

    // Scalefactors, then Huffman values, requantized into the channel's spectrum. A granule whose scalefactors run
    // past its part2_3_length is silent.
    private void DecodeGranule(ref GranuleInfo granule, Mp3Header header, int gr, int ch, int position)
    {
        var bits = new Mp3Bits(_main, position);
        var end = position + granule.Part23Length;
        if (header.Version == MpegVersion.Mpeg1)
        {
            ReadScalefactors(ref bits, granule, gr, _scalefactors[ch]);
        }
        else
        {
            ReadLsfScalefactors(ref bits, ref granule, header.Intensity && ch == 1, _scalefactors[ch]);
        }

        var spectrum = _spectra[ch];
        if (bits.Position > end)
        {
            Array.Clear(spectrum);
            _nonzero[ch] = 0;
            return;
        }

        var count = Huffman(ref bits, granule, end);
        Requantize(granule, header, _scalefactors[ch], count, spectrum);
        _nonzero[ch] = count;
    }

    // MPEG-1 (§2.4.2.7): slen1 for the low bands and slen2 for the high, granule 1 reusing granule 0's in each long
    // band group scfsi marks.
    private static void ReadScalefactors(ref Mp3Bits bits, GranuleInfo granule, int gr, Span<int> scalefactors)
    {
        int slen1 = Mp3Tables.Slen1[granule.ScalefacCompress];
        int slen2 = Mp3Tables.Slen2[granule.ScalefacCompress];
        if (granule.Short)
        {
            if (granule.Mixed)
            {
                for (var band = 0; band < 8; band++)
                {
                    scalefactors[band] = (int)bits.Read(slen1);
                }
            }

            for (var band = granule.Mixed ? 3 : 0; band < 12; band++)
            {
                var slen = band < 6 ? slen1 : slen2;
                for (var w = 0; w < 3; w++)
                {
                    scalefactors[ShortScalefactors + band * 3 + w] = (int)bits.Read(slen);
                }
            }

            return;
        }

        ReadOnlySpan<byte> groups = [0, 6, 11, 16, 21];
        for (var group = 0; group < 4; group++)
        {
            if (gr == 1 && (granule.Scfsi & (8 >> group)) != 0)
            {
                continue;
            }

            var slen = group < 2 ? slen1 : slen2;
            for (var band = groups[group]; band < groups[group + 1]; band++)
            {
                scalefactors[band] = (int)bits.Read(slen);
            }
        }
    }

    // MPEG-2 and 2.5 (13818-3 §2.4.3.2): four partitions whose sizes and bit counts scalefac_compress codes; the
    // right channel of intensity stereo codes them its own way, and marks each band whose value is its largest as not
    // intensity coded.
    private void ReadLsfScalefactors(ref Mp3Bits bits, ref GranuleInfo granule, bool intensityRight, Span<int> scalefactors)
    {
        Span<int> slen = stackalloc int[4];
        int table;
        var compress = granule.ScalefacCompress;
        granule.Preflag = false;
        if (intensityRight)
        {
            compress >>= 1;
            (table, compress) = compress < 180 ? (3, compress) : compress < 244 ? (4, compress - 180) : (5, compress - 244);
        }
        else
        {
            (table, compress) = compress < 400 ? (0, compress) : compress < 500 ? (1, compress - 400) : (2, compress - 500);
            granule.Preflag = table == 2;
        }

        // Each table's sizes are the digits of what is left in mixed radices, the last least significant; a radix of
        // 0 is a size of 0, and the first size is what is left over.
        ReadOnlySpan<byte> radices = table switch
        {
            0 => [0, 5, 4, 4],
            1 => [0, 5, 4, 0],
            2 or 5 => [0, 3, 0, 0],
            3 => [0, 6, 6, 0],
            4 => [0, 4, 4, 0],
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
        };
        for (var part = 3; part > 0; part--)
        {
            slen[part] = radices[part] == 0 ? 0 : compress % radices[part];
            compress = radices[part] == 0 ? compress : compress / radices[part];
        }

        slen[0] = compress;

        var layout = granule.Short ? granule.Mixed ? 2 : 1 : 0;
        var partitions = Mp3Tables.LsfPartitions.Slice((table * 3 + layout) * 4, 4);
        var slot = 0;
        for (var part = 0; part < 4; part++)
        {
            var width = slen[part];
            var largest = (1 << width) - 1;
            for (var n = 0; n < partitions[part]; n++, slot++)
            {
                var value = (int)bits.Read(width);
                var at = LsfSlot(slot, layout);
                scalefactors[at] = value;
                if (intensityRight)
                {
                    _illegal[at] = width > 0 && value == largest;
                }
            }
        }
    }

    // Where the `slot`th LSF scalefactor goes: long bands in order; short bands' windows in order; mixed, six long
    // bands then short bands from 3.
    private static int LsfSlot(int slot, int layout) => layout switch
    {
        0 => slot,
        1 => ShortScalefactors + slot,
        2 => slot < 6 ? slot : ShortScalefactors + 9 + (slot - 6),
        _ => throw new ArgumentOutOfRangeException(nameof(layout), layout, null),
    };

    // The big values in their three regions, then count1's quadruples to the end of part 3; how many lines it decoded,
    // every line from there on zero. A quadruple that runs past the end is dropped, as other decoders drop it.
    private int Huffman(ref Mp3Bits bits, GranuleInfo granule, int end)
    {
        var values = _quantized;
        var bigEnd = granule.BigValues * 2;
        var line = 0;
        for (var region = 0; region < 3; region++)
        {
            var regionEnd = region switch
            {
                0 => Math.Min(granule.Region1, bigEnd),
                1 => Math.Min(Math.Max(granule.Region2, line), bigEnd),
                _ => bigEnd,
            };
            regionEnd = Math.Max(regionEnd, line);
            var select = granule.TableOf(region);
            var table = _bigValues[select];
            if (table == null)
            {
                values.AsSpan(line, regionEnd - line).Clear();
                line = regionEnd;
                continue;
            }

            int linbits = Mp3Huffman.Linbits[select];
            while (line < regionEnd)
            {
                if (bits.Position >= end)
                {
                    values.AsSpan(line, regionEnd - line).Clear();
                    line = regionEnd;
                    break;
                }

                var pair = table.Decode(ref bits);
                values[line++] = Signed(ref bits, pair >> 4, linbits);
                values[line++] = Signed(ref bits, pair & 15, linbits);
            }
        }

        while (line + 4 <= Lines && bits.Position < end)
        {
            var quad = granule.Count1TableB ? 15 - (int)bits.Read(4) : _quadA.Decode(ref bits);
            var v = Signed(ref bits, (quad >> 3) & 1, 0);
            var w = Signed(ref bits, (quad >> 2) & 1, 0);
            var x = Signed(ref bits, (quad >> 1) & 1, 0);
            var y = Signed(ref bits, quad & 1, 0);
            if (bits.Position > end)
            {
                break;
            }

            values[line++] = v;
            values[line++] = w;
            values[line++] = x;
            values[line++] = y;
        }

        values.AsSpan(line).Clear();
        return line;
    }

    private static int Signed(ref Mp3Bits bits, int value, int linbits)
    {
        if (linbits > 0 && value == 15)
        {
            value += (int)bits.Read(linbits);
        }

        return value != 0 && bits.ReadFlag() ? -value : value;
    }

    // |v|^(4/3) times 2^(gain/4), each band's gain the global gain less its scalefactor (§2.4.3.4).
    private void Requantize(GranuleInfo granule, Mp3Header header, ReadOnlySpan<int> scalefactors, int count,
        Span<float> spectrum)
    {
        spectrum.Clear();
        var table = header.BandTable;
        var shift = granule.ScalefacScale ? 4 : 2;
        var gain = granule.GlobalGain - 210;
        var longEnd = granule.Short ? granule.Mixed ? header.Version == MpegVersion.Mpeg1 ? 8 : 6 : 0 : Mp3Tables.LongBands;
        for (var band = 0; band < longEnd; band++)
        {
            var from = Mp3Tables.LongBound(table, band);
            var to = Math.Min(Mp3Tables.LongBound(table, band + 1), count);
            if (from >= to)
            {
                break;
            }

            var pre = granule.Preflag ? Mp3Tables.Pretab[band] : 0;
            Scale(from, to, gain - (scalefactors[band] + pre) * shift, spectrum);
        }

        if (!granule.Short)
        {
            return;
        }

        for (var band = granule.Mixed ? 3 : 0; band < Mp3Tables.ShortBands; band++)
        {
            var bandStart = Mp3Tables.ShortBound(table, band);
            var width = Mp3Tables.ShortBound(table, band + 1) - bandStart;
            for (var w = 0; w < 3; w++)
            {
                var from = 3 * bandStart + w * width;
                var to = Math.Min(from + width, count);
                if (from >= to)
                {
                    return;
                }

                var exponent = gain - 8 * granule.SubblockGain(w) - scalefactors[ShortScalefactors + band * 3 + w] * shift;
                Scale(from, to, exponent, spectrum);
            }
        }
    }

    private void Scale(int from, int to, int quarters, Span<float> spectrum)
    {
        var scale = MathF.ScaleB(Mp3Tables.QuarterPowers[quarters & 3], quarters >> 2);
        var pow43 = _pow43;
        for (var i = from; i < to; i++)
        {
            var value = _quantized[i];
            spectrum[i] = value < 0 ? -pow43[-value] * scale : pow43[value] * scale;
        }
    }

    // Joint stereo (§2.4.3.4.9): bands above the right channel's last nonzero value whose intensity position is legal
    // are intensity coded from the left; every other band is mid/side where mid/side is on.
    private void Stereo(Mp3Header header, GranuleInfo right)
    {
        var count = Math.Max(_nonzero[0], _nonzero[1]);
        if (header.Intensity)
        {
            Intensity(header, right);
            _nonzero[0] = _nonzero[1] = Lines;
            return;
        }

        if (header.MidSide)
        {
            MidSide(0, count);
        }

        _nonzero[0] = _nonzero[1] = count;
    }

    private void MidSide(int from, int to)
    {
        var left = _spectra[0];
        var right = _spectra[1];
        for (var i = from; i < to; i++)
        {
            var m = left[i];
            var s = right[i];
            left[i] = (m + s) * InverseRoot2;
            right[i] = (m - s) * InverseRoot2;
        }
    }

    private void Intensity(Mp3Header header, GranuleInfo right)
    {
        var table = header.BandTable;
        var scalefactors = _scalefactors[1];
        var spectrum = _spectra[1];
        var mpeg1 = header.Version == MpegVersion.Mpeg1;
        var longEnd = right.Short ? right.Mixed ? mpeg1 ? 8 : 6 : 0 : Mp3Tables.LongBands;
        var found = false;
        if (right.Short)
        {
            Span<bool> foundIn = stackalloc bool[3];
            for (var band = Mp3Tables.ShortBands - 1; band >= (right.Mixed ? 3 : 0); band--)
            {
                var bandStart = Mp3Tables.ShortBound(table, band);
                var width = Mp3Tables.ShortBound(table, band + 1) - bandStart;

                // The last band has no scalefactor: it takes the band below's.
                var positionBand = Math.Min(band, Mp3Tables.ShortBands - 2);
                for (var w = 2; w >= 0; w--)
                {
                    var from = 3 * bandStart + w * width;
                    foundIn[w] |= AnyNonzero(spectrum.AsSpan(from, width));
                    var slot = ShortScalefactors + positionBand * 3 + w;
                    ApplyBand(header, right, from, from + width, !foundIn[w], scalefactors[slot], _illegal[slot]);
                }
            }

            found = foundIn[0] || foundIn[1] || foundIn[2];
        }

        for (var band = longEnd - 1; band >= 0; band--)
        {
            var from = Mp3Tables.LongBound(table, band);
            var to = Mp3Tables.LongBound(table, band + 1);
            found |= AnyNonzero(spectrum.AsSpan(from, to - from));
            var positionBand = Math.Min(band, Mp3Tables.LongBands - 2);
            ApplyBand(header, right, from, to, !found, scalefactors[positionBand], _illegal[positionBand]);
        }
    }

    private static bool AnyNonzero(ReadOnlySpan<float> values)
    {
        foreach (var value in values)
        {
            if (value != 0f)
            {
                return true;
            }
        }

        return false;
    }

    private void ApplyBand(Mp3Header header, GranuleInfo right, int from, int to, bool above, int position, bool illegal)
    {
        var mpeg1 = header.Version == MpegVersion.Mpeg1;
        if (!above || (mpeg1 ? position >= 7 : illegal))
        {
            if (header.MidSide)
            {
                MidSide(from, to);
            }

            return;
        }

        float kl, kr;
        if (mpeg1)
        {
            if (position == 6)
            {
                (kl, kr) = (1f, 0f);
            }
            else
            {
                var ratio = Math.Tan(position * Math.PI / 12);
                (kl, kr) = ((float)(ratio / (1 + ratio)), (float)(1 / (1 + ratio)));
            }
        }
        else
        {
            var io = (right.ScalefacCompress & 1) != 0 ? 0.70710678 : 0.84089642;
            (kl, kr) = position == 0 ? (1f, 1f)
                : (position & 1) != 0 ? ((float)Math.Pow(io, (position + 1) / 2), 1f)
                : (1f, (float)Math.Pow(io, position / 2));
        }

        var left = _spectra[0];
        var rightSpectrum = _spectra[1];
        for (var i = from; i < to; i++)
        {
            var value = left[i];
            left[i] = value * kl;
            rightSpectrum[i] = value * kr;
        }
    }

    // Reorder, alias reduction, the inverse MDCT with its overlap, frequency inversion and the synthesis filterbank
    // (§2.4.3.4.10 to §2.4.3.2), one granule of one channel into _pending.
    private void Synthesize(int ch, GranuleInfo granule, int table, int gr)
    {
        var spectrum = _spectra[ch];
        var count = _nonzero[ch];
        if (granule.Short)
        {
            count = Reorder(spectrum, table, granule.Mixed, count);
        }

        // Values reach past the last nonzero one by the alias butterflies' 8 lines, into the next subband at most.
        var active = Math.Min(Subbands, (count + SubbandLines - 1) / SubbandLines + 1);
        var aliasBands = granule.Short ? granule.Mixed ? 2 : 0 : active;
        Antialias(spectrum, Math.Min(aliasBands, Subbands));

        var overlap = _overlap[ch];
        for (var sb = 0; sb < Subbands; sb++)
        {
            var at = sb * SubbandLines;
            if (sb >= active)
            {
                overlap.AsSpan(at, SubbandLines).CopyTo(spectrum.AsSpan(at, SubbandLines));
                overlap.AsSpan(at, SubbandLines).Clear();
            }
            else
            {
                var blockType = granule.Mixed && sb < 2 ? 0 : granule.BlockType;
                if (blockType == 2)
                {
                    ShortImdct(spectrum.AsSpan(at, SubbandLines));
                }
                else
                {
                    LongImdct(spectrum.AsSpan(at, SubbandLines), Mp3Tables.LongWindows[blockType]);
                }

                for (var i = 0; i < SubbandLines; i++)
                {
                    spectrum[at + i] = _imdct[i] + overlap[at + i];
                    overlap[at + i] = _imdct[SubbandLines + i];
                }
            }

            if ((sb & 1) != 0)
            {
                for (var i = 1; i < SubbandLines; i += 2)
                {
                    spectrum[at + i] = -spectrum[at + i];
                }
            }
        }

        var channels = Channels;
        var output = _pending.AsSpan(gr * Lines * channels);
        for (var t = 0; t < SubbandLines; t++)
        {
            Filterbank(ch, spectrum, t, output.Slice(t * Subbands * channels));
        }
    }

    // Short blocks' values in band, window, line order to band, line, window, so each subband's 18 lines are its 6
    // frequencies of each window in turn; returns where the values may be nonzero to, to the end of a band.
    private int Reorder(float[] spectrum, int table, bool mixed, int count)
    {
        var reached = count;
        for (var band = mixed ? 3 : 0; band < Mp3Tables.ShortBands; band++)
        {
            var bandStart = Mp3Tables.ShortBound(table, band);
            var width = Mp3Tables.ShortBound(table, band + 1) - bandStart;
            var from = 3 * bandStart;
            if (from >= count)
            {
                break;
            }

            for (var w = 0; w < 3; w++)
            {
                for (var i = 0; i < width; i++)
                {
                    _reorder[from + i * 3 + w] = spectrum[from + w * width + i];
                }
            }

            _reorder.AsSpan(from, 3 * width).CopyTo(spectrum.AsSpan(from));
            reached = Math.Max(reached, from + 3 * width);
        }

        return Math.Min(reached, Lines);
    }

    // The butterflies between each subband and the one below it, for the first `subbands` subbands (§2.4.3.4.10).
    private static void Antialias(Span<float> spectrum, int subbands)
    {
        var cs = Mp3Tables.AliasCs;
        var ca = Mp3Tables.AliasCa;
        for (var sb = 1; sb < subbands; sb++)
        {
            var edge = sb * SubbandLines;
            for (var i = 0; i < 8; i++)
            {
                var lo = edge - 1 - i;
                var hi = edge + i;
                var a = spectrum[lo];
                var b = spectrum[hi];
                spectrum[lo] = a * cs[i] - b * ca[i];
                spectrum[hi] = b * cs[i] + a * ca[i];
            }
        }
    }

    // The 36-point inverse MDCT of one subband's 18 lines, windowed, into _imdct (§2.4.3.4.10.2).
    private void LongImdct(ReadOnlySpan<float> lines, float[] window)
    {
        var cosines = Mp3Tables.LongCosines;
        var output = _imdct;
        for (var row = 0; row < 18; row++)
        {
            var sum = 0f;
            var cos = cosines.AsSpan(row * 18, 18);
            for (var k = 0; k < 18; k++)
            {
                sum += lines[k] * cos[k];
            }

            if (row < 9)
            {
                output[row] = sum * window[row];
                output[17 - row] = -sum * window[17 - row];
            }
            else
            {
                var i = row + 9;
                output[i] = sum * window[i];
                output[53 - i] = sum * window[53 - i];
            }
        }
    }

    // Three 12-point inverse MDCTs, one a window, each windowed and overlapped at 6, 12 and 18 in _imdct.
    private void ShortImdct(ReadOnlySpan<float> lines)
    {
        var cosines = Mp3Tables.ShortCosines;
        var window = Mp3Tables.ShortWindow;
        var output = _imdct;
        Array.Clear(output);
        Span<float> block = stackalloc float[12];
        for (var w = 0; w < 3; w++)
        {
            for (var row = 0; row < 6; row++)
            {
                var sum = 0f;
                for (var k = 0; k < 6; k++)
                {
                    sum += lines[k * 3 + w] * cosines[row * 6 + k];
                }

                if (row < 3)
                {
                    block[row] = sum;
                    block[5 - row] = -sum;
                }
                else
                {
                    var i = row + 3;
                    block[i] = sum;
                    block[17 - i] = sum;
                }
            }

            for (var i = 0; i < 12; i++)
            {
                output[6 + 6 * w + i] += block[i] * window[i];
            }
        }
    }

    // One time slot of the polyphase synthesis filterbank (§2.4.3.2, Figure A.2): the 32 subbands' sample at line `t`
    // matrixed into V, then 32 samples windowed from the last 16 slots of V. Vectors run across rows and output
    // samples, never across a sum, so each value is summed in the same order whatever the vector width.
    private void Filterbank(int ch, ReadOnlySpan<float> spectrum, int t, Span<float> output)
    {
        var rows = MemoryMarshal.Cast<float, Vector<float>>(_rows.AsSpan());
        rows.Clear();
        var cosines = MemoryMarshal.Cast<float, Vector<float>>(Mp3Tables.SynthesisCosines.AsSpan());
        var perInput = rows.Length;
        for (var k = 0; k < Subbands; k++)
        {
            var sample = spectrum[k * SubbandLines + t];
            if (sample == 0f)
            {
                continue;
            }

            var scaled = new Vector<float>(sample);
            var row = cosines.Slice(k * perInput, perInput);
            for (var r = 0; r < perInput; r++)
            {
                rows[r] += scaled * row[r];
            }
        }

        // V is kept twice over, 1024 values and their copy after, so 1024 values from any slot's start are in a row.
        var v = _synthesis[ch];
        var at = (_synthesisAt[ch] - 64) & 1023;
        _synthesisAt[ch] = at;

        // V[0..15] are the first rows and V[17..32] their negatives in reverse, V[16] is 0; V[33..48] are the last
        // rows and V[49..63] mirror V[47..33].
        var values = v.AsSpan(at, 64);
        for (var i = 0; i < 16; i++)
        {
            values[i] = _rows[i];
            values[32 - i] = -_rows[i];
        }

        values[16] = 0f;
        for (var i = 33; i <= 48; i++)
        {
            values[i] = values[96 - i] = _rows[i - 17];
        }

        values.CopyTo(v.AsSpan(at + 1024, 64));

        var window = Mp3Tables.SynthesisWindow;
        var width = Vector<float>.Count;
        var channels = Channels;
        for (var j = 0; j < Subbands; j += width)
        {
            var sum = Vector<float>.Zero;
            for (var m = 0; m < 8; m++)
            {
                sum += new Vector<float>(window, 64 * m + j) * new Vector<float>(v, at + 128 * m + j);
                sum += new Vector<float>(window, 64 * m + 32 + j) * new Vector<float>(v, at + 128 * m + 96 + j);
            }

            for (var lane = 0; lane < width; lane++)
            {
                output[(j + lane) * channels + ch] = sum[lane];
            }
        }
    }

    private static T[][] Arrays<T>(int count, int length)
    {
        var arrays = new T[count][];
        for (var i = 0; i < count; i++)
        {
            arrays[i] = new T[length];
        }

        return arrays;
    }
}
