using ZGF.Audio.Decoding.Ogg;

namespace ZGF.Audio.Decoding.Vorbis;

/// <summary>One voice's way through a Vorbis source (Vorbis I §4.3): packets decoded one at a time, overlapped with the
/// one before, trimmed to the source's frames. Allocates only when built; used by one thread at a time.</summary>
internal sealed class VorbisDecoder : IAudioDecoder
{
    private readonly VorbisSetup _setup;
    private readonly VorbisSynthesis _synthesis;
    private readonly VorbisTimeline _timeline;
    private readonly OggPackets _packets;
    private readonly byte[] _packet;
    private readonly float[][] _spectra;
    private readonly float[][] _blocks;
    private readonly float[][] _overlap;
    private readonly float[] _pending;
    private readonly float[] _imdctScratch;
    private readonly int[] _ys;
    private readonly bool[] _postUsed;
    private readonly bool[] _floorUsed;
    private readonly bool[] _noResidue;
    private readonly int[] _bundle;
    private readonly bool[] _bundleSkip;
    private readonly ResidueScratch _residueScratch;

    // The previous block's size; 0 before the first packet after a start or seek, which yields nothing.
    private int _previousSize;
    private int _pendingStart;
    private int _pendingCount;

    // The decoded frame of _pending's first frame (or of the next frame to come, when it is empty).
    private DecodedFrame _decodedNext;

    public VorbisDecoder(byte[] file, OggStream stream, VorbisSetup setup, VorbisSynthesis synthesis, VorbisTimeline timeline)
    {
        _setup = setup;
        _synthesis = synthesis;
        _timeline = timeline;
        _packets = new OggPackets(file, stream, CancellationToken.None);
        var channels = setup.Channels;
        var longBlock = setup.LongBlock;
        _packet = new byte[timeline.LargestPacket];
        _spectra = Arrays(channels, longBlock / 2);
        _blocks = Arrays(channels, longBlock);
        _overlap = Arrays(channels, longBlock / 2);
        _pending = new float[channels * (longBlock / 2)];
        _imdctScratch = new float[longBlock / 2];
        _ys = new int[channels * Floor1.MostValues];
        _postUsed = new bool[Floor1.MostValues];
        _floorUsed = new bool[channels];
        _noResidue = new bool[channels];
        _bundle = new int[channels];
        _bundleSkip = new bool[channels];
        _residueScratch = new ResidueScratch(channels, longBlock);
        Seek(0);
    }

    /// <summary>The memory one decoder of <paramref name="setup"/> holds, its packet buffer
    /// <paramref name="largestPacket"/> bytes: what the constructor allocates, array by array, counted as
    /// <see cref="SourceBudget"/> counts them.</summary>
    public static long BytesFor(VorbisSetup setup, int largestPacket)
    {
        long channels = setup.Channels;
        long block = setup.LongBlock;
        var objects = 3L * SourceBudget.ObjectBytes;
        var packet = Bytes(largestPacket, sizeof(byte));
        var perChannel = 3 * Bytes(channels, IntPtr.Size) + channels * (Bytes(block / 2, sizeof(float)) +
            Bytes(block, sizeof(float)) + Bytes(block / 2, sizeof(float)));
        var pending = Bytes(channels * (block / 2), sizeof(float)) + Bytes(block / 2, sizeof(float));
        var floors = Bytes(channels * Floor1.MostValues, sizeof(int)) + Bytes(Floor1.MostValues, sizeof(bool)) +
                     2 * Bytes(channels, sizeof(bool));
        var bundles = Bytes(channels, sizeof(int)) + Bytes(channels, sizeof(bool));
        return objects + packet + perChannel + pending + floors + bundles + ResidueScratch.BytesFor(setup.Channels, setup.LongBlock);
    }

    // An array as the runtime lays it out: its header, then its items, to a whole word.
    internal static long Bytes(long count, int size) => SourceBudget.ArrayOverhead + (count * size + 7) / 8 * 8;

    public int Channels => _setup.Channels;

    public long Frames => _timeline.Frames;

    public long Position { get; private set; }

    /// <summary>How many packets it has read since it was made: what a seek costs, for the tests.</summary>
    internal long PacketsRead { get; private set; }

    /// <summary>Reads as <see cref="ReadUnclamped"/> does, then makes each sample finite and within −1 to 1: NaN
    /// becomes 0, the rest is clamped.</summary>
    public int Read(Span<float> into)
    {
        var read = ReadUnclamped(into);
        foreach (ref var value in into[..(read * Channels)])
        {
            value = float.IsNaN(value) ? 0f : Math.Clamp(value, -1f, 1f);
        }

        return read;
    }

    /// <summary>Reads as the decode gives samples, past ±1 where the stream's spectrum puts them: what libvorbis'
    /// ov_read_float gives, for the reference comparisons.</summary>
    internal int ReadUnclamped(Span<float> into)
    {
        var channels = Channels;
        var wanted = (int)Math.Min(into.Length / channels, Frames - Position);
        var written = 0;
        while (written < wanted)
        {
            if (_pendingCount == 0)
            {
                // The timeline counted Frames from these very packets, so they can't run out first.
                if (!DecodePacket())
                {
                    throw new InvalidOperationException("The Vorbis packets ended before the timeline's frames.");
                }

                continue;
            }

            // Frames before the position (a stream's leading trim, or a seek's run-up) are dropped.
            var ahead = _decodedNext.Before(_timeline.DecodedOf(Position));
            if (ahead > 0)
            {
                var drop = (int)Math.Min(_pendingCount, ahead);
                Consume(drop);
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

    public void Seek(long frame)
    {
        var (anchor, _) = _timeline.AnchorFor(frame);
        _packets.MoveTo(anchor.Predecessor);
        _previousSize = 0;
        _pendingStart = 0;
        _pendingCount = 0;
        _decodedNext = anchor.Begins;
        Position = Math.Clamp(frame, 0, Frames);
    }

    private void Consume(int frames)
    {
        _pendingStart += frames;
        _pendingCount -= frames;
        _decodedNext = _decodedNext.After(frames);
        if (_pendingCount == 0)
        {
            _pendingStart = 0;
        }
    }

    // Decodes the next packet into _pending; false at the stream's end. A packet that isn't audio, or is cut short in
    // its prefix, yields nothing and leaves the overlap as it was.
    private bool DecodePacket()
    {
        if (!_packets.TryNext(_packet, out var packet))
        {
            return false;
        }

        PacketsRead++;
        // The timeline measured these very packets.
        if (packet.Length > _packet.Length)
        {
            throw new InvalidOperationException("A Vorbis packet is longer than the timeline found.");
        }

        var reader = new BitReader(_packet.AsSpan(0, packet.Length));
        if (!VorbisPrefix.TryRead(ref reader, _setup, out var prefix))
        {
            return true;
        }

        var size = prefix.BlockSize(_setup);
        var half = size / 2;
        var mapping = _setup.Mappings[_setup.Modes[prefix.Mode].Mapping];
        var channels = Channels;

        // Floors (Vorbis I §4.3.2): a channel whose floor is unused, or cut by the packet's end, is silent.
        for (var c = 0; c < channels; c++)
        {
            var floor = _setup.Floors[mapping.SubmapFloors[mapping.Mux[c]]];
            _floorUsed[c] = floor.TryDecode(ref reader, _setup.Codebooks, _ys.AsSpan(c * Floor1.MostValues, Floor1.MostValues));
            _noResidue[c] = !_floorUsed[c];
        }

        // Nonzero vector propagation (§4.3.3): a coupled pair decodes both residues if either has a floor.
        for (var s = 0; s < mapping.Magnitudes.Length; s++)
        {
            var m = mapping.Magnitudes[s];
            var a = mapping.Angles[s];
            if (!_noResidue[m] || !_noResidue[a])
            {
                _noResidue[m] = false;
                _noResidue[a] = false;
            }
        }

        // Residues per submap (§4.3.4).
        for (var submap = 0; submap < mapping.SubmapResidues.Length; submap++)
        {
            var count = 0;
            for (var c = 0; c < channels; c++)
            {
                if (mapping.Mux[c] == submap)
                {
                    _bundle[count] = c;
                    _bundleSkip[count] = _noResidue[c];
                    count++;
                }
            }

            _setup.Residues[mapping.SubmapResidues[submap]].Decode(ref reader, _setup.Codebooks, _spectra,
                _bundle.AsSpan(0, count), _bundleSkip.AsSpan(0, count), half, _residueScratch);
        }

        // Inverse coupling, last step first (§4.3.5).
        for (var s = mapping.Magnitudes.Length - 1; s >= 0; s--)
        {
            var magnitude = _spectra[mapping.Magnitudes[s]];
            var angle = _spectra[mapping.Angles[s]];
            for (var i = 0; i < half; i++)
            {
                var m = magnitude[i];
                var a = angle[i];
                float newM, newA;
                if (m > 0)
                {
                    if (a > 0)
                    {
                        newM = m;
                        newA = m - a;
                    }
                    else
                    {
                        newA = m;
                        newM = m + a;
                    }
                }
                else if (a > 0)
                {
                    newM = m;
                    newA = m + a;
                }
                else
                {
                    newA = m;
                    newM = m - a;
                }

                magnitude[i] = newM;
                angle[i] = newA;
            }
        }

        // Floor times residue (§4.3.6), then the inverse MDCT (§4.3.7); the window is applied in the overlap.
        var imdct = _synthesis.ImdctFor(size);
        for (var c = 0; c < channels; c++)
        {
            var spectrum = _spectra[c].AsSpan(0, half);
            var block = _blocks[c].AsSpan(0, size);
            if (!_floorUsed[c])
            {
                block.Clear();
                continue;
            }

            var floor = _setup.Floors[mapping.SubmapFloors[mapping.Mux[c]]];
            floor.Apply(_ys.AsSpan(c * Floor1.MostValues, Floor1.MostValues), _postUsed, spectrum, _synthesis.FromDb);
            imdct.Inverse(spectrum, block, _imdctScratch);
        }

        Overlap(size);
        return true;
    }

    // Adds this block's left part to the previous block's right part (§4.3.8): the frames from the previous block's
    // centre to this one's, previous/4 + size/4 of them. The first block after a start or seek yields none.
    //
    // The overlap is shaped by the two blocks' sizes, as libvorbis' block.c shapes it, not by the window flags a long
    // block's prefix carries: they agree in a well-made stream, and where they don't, libvorbis is what files are made
    // to play in. The slopes run over the shorter block's half, centred on each block's quarter; outside them the
    // previous block's part counts whole up to the slope and this block's whole after it.
    private void Overlap(int size)
    {
        var channels = Channels;
        var previous = _previousSize;
        _previousSize = size;
        var half = size / 2;
        if (previous == 0)
        {
            for (var c = 0; c < channels; c++)
            {
                _blocks[c].AsSpan(half, half).CopyTo(_overlap[c]);
            }

            return;
        }

        var slope = Math.Min(previous, size) / 2;
        var rise = _synthesis.SlopeOf(slope);
        var slopeStart = previous / 4 - slope / 2;
        var thisStart = size / 4 - slope / 2;
        var count = previous / 4 + size / 4;
        for (var c = 0; c < channels; c++)
        {
            var before = _overlap[c].AsSpan(0, previous / 2);
            var block = _blocks[c].AsSpan(0, size);
            for (var j = 0; j < slopeStart; j++)
            {
                _pending[j * channels + c] = before[j];
            }

            for (var i = 0; i < slope; i++)
            {
                var j = slopeStart + i;
                _pending[j * channels + c] = before[j] * rise[slope - 1 - i] + block[thisStart + i] * rise[i];
            }

            for (var j = slopeStart + slope; j < count; j++)
            {
                _pending[j * channels + c] = block[thisStart + j - slopeStart];
            }

            block[half..].CopyTo(_overlap[c]);
        }

        _pendingStart = 0;
        _pendingCount = count;
    }

    private static float[][] Arrays(int count, int length)
    {
        var arrays = new float[count][];
        for (var i = 0; i < count; i++)
        {
            arrays[i] = new float[length];
        }

        return arrays;
    }
}
