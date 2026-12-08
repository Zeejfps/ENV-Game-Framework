using System.Buffers.Binary;

namespace ZGF.Audio.Decoding.Mp3;

/// <summary>One audio frame of the index: where it starts, how far back its main data begins, and how many bytes of
/// main data its own slot holds.</summary>
internal readonly record struct Mp3Frame(int Offset, short MainDataBegin, short MainDataBytes);

/// <summary>An MP3 file's frames, found at open: its tags passed over, its frames walked header to header into an
/// index, damage between them resynchronised, and its timeline laid out from the index and the LAME tag.
/// Immutable.</summary>
internal sealed class Mp3Stream
{
    /// <summary>The samples a Layer III decoder's filters delay its output by: what decoders trim, past the
    /// encoder's own delay, for the first sample to be the encoder's first.</summary>
    public const int DecoderDelay = 529;

    /// <summary>How far past damage a frame is looked for before the stream is taken to end there.</summary>
    public const int SearchBytes = 64 * 1024;

    private const int CancelEvery = 4096;

    private Mp3Stream(Mp3Header first, Mp3Frame[] index, int frameCount, long start, long frames, bool gapless,
        bool truncated, int resyncs)
    {
        First = first;
        Index = index;
        FrameCount = frameCount;
        Start = start;
        Frames = frames;
        Gapless = gapless;
        Truncated = truncated;
        Resyncs = resyncs;
    }

    /// <summary>The first audio frame's header: its version, rate and channels are the stream's.</summary>
    public Mp3Header First { get; }

    /// <summary>The audio frames, <see cref="FrameCount"/> of them, in order; the array may be longer.</summary>
    public Mp3Frame[] Index { get; }

    public int FrameCount { get; }

    public int SamplesPerFrame => First.SamplesPerFrame;

    /// <summary>The decoded sample that is the played frame 0.</summary>
    public long Start { get; }

    /// <summary>How many frames it plays.</summary>
    public long Frames { get; }

    /// <summary>Whether the LAME tag gave its exact start and end and the frames are all there to play them.</summary>
    public bool Gapless { get; }

    /// <summary>Whether it ends before its last frame does, or where damage left no frame to go on from.</summary>
    public bool Truncated { get; }

    /// <summary>How many times damage between frames was passed over.</summary>
    public int Resyncs { get; }

    /// <exception cref="AudioFormatException">There are no frames to play, or a tag runs past the file.</exception>
    /// <exception cref="AudioLimitException">It is past a limit.</exception>
    /// <exception cref="AudioUnsupportedException">It is MPEG audio of another layer, or free format.</exception>
    public static Mp3Stream Read(byte[] bytes, AudioOpenLimits limits, SourceBudget budget, CancellationToken ct)
    {
        var file = bytes.AsSpan();
        var start = AfterId3v2(file);
        var end = BeforeTrailingTags(file, start);
        switch (Mp3Header.TryRead(file[start..end], out _))
        {
            case HeaderKind.LayerOne:
                throw new AudioUnsupportedException("MPEG Layer I");
            case HeaderKind.LayerTwo:
                throw new AudioUnsupportedException("MPEG Layer II");
            case HeaderKind.FreeFormat:
                throw new AudioUnsupportedException("Free-format MP3");
        }

        var at = FindFrame(file, start, end, null);
        if (at < 0)
        {
            throw new AudioFormatException("No MP3 frame was found.");
        }

        Mp3Header.TryRead(file[at..end], out var first);
        if (first.Channels > limits.MostChannels)
        {
            throw new AudioLimitException(AudioLimit.Channels, "The MP3 has more channels than allowed.");
        }

        var rate = SampleRate.Of(first.Hertz);
        var spf = first.SamplesPerFrame;
        var longest = rate.FrameAt(limits.Longest);
        var lame = LameTag.Read(file.Slice(at, first.FrameBytes), first);
        if (lame.IsInfoFrame)
        {
            at += first.FrameBytes;
        }

        budget.TakeObject();
        var index = budget.Array<Mp3Frame>(0);
        var count = 0;
        var resyncs = 0;
        var truncated = false;
        var steps = 0;
        while (at < end)
        {
            if (++steps % CancelEvery == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            var kind = Mp3Header.TryRead(file[at..end], out var header);
            if (kind == HeaderKind.LayerThree && header.Continues(first))
            {
                if ((long)at + header.FrameBytes > end)
                {
                    truncated = true;
                    break;
                }

                // The most a LAME tag trims is 8,190 samples, so past this the stream is too long whatever it says.
                if ((long)(count + 1) * spf - DecoderDelay - 8190 > longest)
                {
                    throw new AudioLimitException(AudioLimit.Duration, "The sound is too long.");
                }

                if (count == index.Length)
                {
                    index = budget.Grow(index);
                }

                index[count++] = new Mp3Frame(at, (short)MainDataBegin(file.Slice(at, header.FrameBytes), header),
                    (short)header.MainDataBytes);
                at += header.FrameBytes;
                continue;
            }

            // A stream of another rate or channel count going on from here ends this one.
            if (kind == HeaderKind.LayerThree && FrameFollows(file, at, end, header))
            {
                truncated = true;
                break;
            }

            var next = FindFrame(file, at + 1, end, first);
            if (next < 0)
            {
                truncated = file[at..end].ContainsAnyExcept((byte)0);
                break;
            }

            resyncs++;
            at = next;
        }

        if (count == 0)
        {
            throw new AudioFormatException("The MP3 has no audio frames.");
        }

        var decoded = (long)count * spf;
        long played;
        long from;
        var gapless = lame.Valid && lame.Frames == count && resyncs == 0 && !truncated &&
                      lame.Delay + lame.Padding <= decoded;
        if (gapless)
        {
            from = lame.Delay + DecoderDelay;
            played = decoded - lame.Delay - lame.Padding;
        }
        else
        {
            from = DecoderDelay;
            played = decoded - DecoderDelay;
        }

        if (rate.Duration(played) > limits.Longest)
        {
            throw new AudioLimitException(AudioLimit.Duration, "The sound is too long.");
        }

        return new Mp3Stream(first, index, count, from, played, gapless, truncated, resyncs);
    }

    /// <summary>Where the first frame at or after <paramref name="from"/> (and within <see cref="SearchBytes"/> of it)
    /// starts: a Layer III header continuing <paramref name="stream"/> (any, if null) whose frame either ends the data or
    /// is followed by another such header; −1 if there is none.</summary>
    private static int FindFrame(ReadOnlySpan<byte> file, int from, int end, Mp3Header? stream)
    {
        var last = (int)Math.Min(end - Mp3Header.Bytes, (long)from + SearchBytes);
        for (var at = from; at <= last; at++)
        {
            if (file[at] != 0xFF)
            {
                continue;
            }

            if (Mp3Header.TryRead(file[at..end], out var header) != HeaderKind.LayerThree ||
                (stream != null && !header.Continues(stream.Value)))
            {
                continue;
            }

            if ((long)at + header.FrameBytes == end || FrameFollows(file, at, end, header))
            {
                return at;
            }
        }

        return -1;
    }

    // Whether the frame at `at` is followed by a header that continues it.
    private static bool FrameFollows(ReadOnlySpan<byte> file, int at, int end, Mp3Header header)
    {
        var next = (long)at + header.FrameBytes;
        return next < end && Mp3Header.TryRead(file[(int)next..end], out var after) == HeaderKind.LayerThree &&
               after.Continues(header);
    }

    private static int MainDataBegin(ReadOnlySpan<byte> frame, Mp3Header header)
    {
        var at = header.SideInfoOffset;
        var word = (frame[at] << 8) | frame[at + 1];
        return header.Version == MpegVersion.Mpeg1 ? word >> 7 : word >> 8;
    }

    // Every ID3v2 tag at the start (with its footer, if it has one).
    private static int AfterId3v2(ReadOnlySpan<byte> file)
    {
        var at = 0;
        while (at + 10 <= file.Length && file.Slice(at, 3).SequenceEqual("ID3"u8) && file[at + 3] != 0xFF &&
               file[at + 4] != 0xFF && (file[at + 6] | file[at + 7] | file[at + 8] | file[at + 9]) < 0x80)
        {
            var size = (file[at + 6] << 21) | (file[at + 7] << 14) | (file[at + 8] << 7) | file[at + 9];
            var footer = (file[at + 5] & 0x10) != 0 ? 10 : 0;
            var next = at + 10L + size + footer;
            if (next > file.Length)
            {
                throw new AudioFormatException("The ID3v2 tag runs past the file.");
            }

            at = (int)next;
        }

        return at;
    }

    // Where the audio ends: before an ID3v1 tag, an APEv2 tag and a Lyrics3 v2 tag, in whatever order they come.
    private static int BeforeTrailingTags(ReadOnlySpan<byte> file, int start)
    {
        var end = file.Length;
        while (true)
        {
            if (end - start >= 128 && file.Slice(end - 128, 3).SequenceEqual("TAG"u8))
            {
                end -= 128;
                continue;
            }

            if (end - start >= 32 && file.Slice(end - 32, 8).SequenceEqual("APETAGEX"u8))
            {
                var size = BinaryPrimitives.ReadUInt32LittleEndian(file[(end - 20)..]);
                var flags = BinaryPrimitives.ReadUInt32LittleEndian(file[(end - 12)..]);
                var total = size + ((flags & 0x8000_0000) != 0 ? 32L : 0);
                if (size >= 32 && total <= end - start)
                {
                    end -= (int)total;
                    continue;
                }
            }

            if (end - start >= 15 && file.Slice(end - 9, 9).SequenceEqual("LYRICS200"u8) &&
                int.TryParse(file.Slice(end - 15, 6), out var lyrics) && lyrics >= 0 && lyrics + 15 <= end - start)
            {
                end -= lyrics + 15;
                continue;
            }

            return end;
        }
    }
}

/// <summary>What a first frame says about the stream, if it is a Xing, Info or VBRI frame rather than audio: the
/// frame count and, from a LAME tag whose CRC holds, the encoder's delay and padding.</summary>
internal readonly record struct LameTag(bool IsInfoFrame, bool Valid, long Frames, int Delay, int Padding)
{
    private const int TagBytes = 36;

    public static LameTag Read(ReadOnlySpan<byte> frame, Mp3Header header)
    {
        if (frame.Length >= 36 + 4 && frame.Slice(36, 4).SequenceEqual("VBRI"u8))
        {
            return new LameTag(IsInfoFrame: true, Valid: false, 0, 0, 0);
        }

        // LAME writes the tag straight after the side information's place in a frame without a CRC, even where the
        // frame has one; a writer that leaves room for the CRC puts it after.
        var xing = Mp3Header.Bytes + header.SideInfoBytes;
        if (!IsXing(frame, xing))
        {
            xing = header.MainDataOffset;
            if (!IsXing(frame, xing))
            {
                return new LameTag(IsInfoFrame: false, Valid: false, 0, 0, 0);
            }
        }

        var flags = BinaryPrimitives.ReadUInt32BigEndian(frame[(xing + 4)..]);
        var at = xing + 8;
        long frames = -1;
        if ((flags & 1) != 0 && at + 4 <= frame.Length)
        {
            frames = BinaryPrimitives.ReadUInt32BigEndian(frame[at..]);
        }

        at += ((flags & 1) != 0 ? 4 : 0) + ((flags & 2) != 0 ? 4 : 0) + ((flags & 4) != 0 ? 100 : 0) + ((flags & 8) != 0 ? 4 : 0);
        if (frames < 0 || at + TagBytes > frame.Length)
        {
            return new LameTag(IsInfoFrame: true, Valid: false, 0, 0, 0);
        }

        var tag = frame.Slice(at, TagBytes);
        var valid = Crc16Arc(frame[..(at + 34)]) == BinaryPrimitives.ReadUInt16BigEndian(tag[34..]);
        var delay = (tag[21] << 4) | (tag[22] >> 4);
        var padding = ((tag[22] & 15) << 8) | tag[23];
        return new LameTag(IsInfoFrame: true, valid, frames, delay, padding);
    }

    private static bool IsXing(ReadOnlySpan<byte> frame, int at) =>
        frame.Length >= at + 8 && (frame.Slice(at, 4).SequenceEqual("Xing"u8) || frame.Slice(at, 4).SequenceEqual("Info"u8));

    // CRC-16/ARC (polynomial 0x8005 reflected, starting at 0), as LAME checks its tag with.
    private static ushort Crc16Arc(ReadOnlySpan<byte> bytes)
    {
        var crc = 0;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xA001 : crc >> 1;
            }
        }

        return (ushort)crc;
    }
}
