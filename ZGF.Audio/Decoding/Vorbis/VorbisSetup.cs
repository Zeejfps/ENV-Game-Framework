using System.Buffers.Binary;
using System.Collections.ObjectModel;
using ZGF.Audio.Decoding.Ogg;
using ZGF.Audio.Signal;

namespace ZGF.Audio.Decoding.Vorbis;

/// <summary>A Vorbis stream's three headers, read and checked (Vorbis I §4.2): everything its packets are decoded by.
/// Immutable; shared by every decoder of a source.</summary>
internal sealed class VorbisSetup
{
    private const int IdentificationLength = 30;

    private VorbisSetup(int channels, SampleRate rate, int shortBlock, int longBlock, Codebook[] codebooks,
        Floor1[] floors, Residue[] residues, Mapping[] mappings, Mode[] modes, OggPackets.PacketStart firstAudio, long bytes)
    {
        Channels = channels;
        Rate = rate;
        ShortBlock = shortBlock;
        LongBlock = longBlock;
        Codebooks = new ReadOnlyCollection<Codebook>(codebooks);
        Floors = new ReadOnlyCollection<Floor1>(floors);
        Residues = new ReadOnlyCollection<Residue>(residues);
        Mappings = new ReadOnlyCollection<Mapping>(mappings);
        Modes = new ReadOnlyCollection<Mode>(modes);
        FirstAudio = firstAudio;
        Bytes = bytes;
    }

    public int Channels { get; }

    public SampleRate Rate { get; }

    /// <summary>The short block's size, 64 to 8192.</summary>
    public int ShortBlock { get; }

    /// <summary>The long block's size, at least the short one's, at most 8192.</summary>
    public int LongBlock { get; }

    public IReadOnlyList<Codebook> Codebooks { get; }

    public IReadOnlyList<Floor1> Floors { get; }

    public IReadOnlyList<Residue> Residues { get; }

    public IReadOnlyList<Mapping> Mappings { get; }

    public IReadOnlyList<Mode> Modes { get; }

    /// <summary>Where the first audio packet begins.</summary>
    public OggPackets.PacketStart FirstAudio { get; }

    /// <summary>The memory it holds.</summary>
    public long Bytes { get; }

    /// <summary>Reads the stream's headers: identification, comment, setup, each in its own packet, the first alone on
    /// the BOS page, each page they end on of granule 0, and the setup ending its page so audio starts a fresh one. What
    /// it makes, it makes through <paramref name="budget"/>; what it keeps is <see cref="Bytes"/>.</summary>
    /// <exception cref="AudioFormatException">A header is malformed, or out of place.</exception>
    /// <exception cref="AudioLimitException">Past a limit: channels, rate, or the setup's memory.</exception>
    /// <exception cref="AudioUnsupportedException">A floor of type 0.</exception>
    public static VorbisSetup Read(byte[] file, OggStream stream, AudioOpenLimits limits, SourceBudget budget, CancellationToken ct)
    {
        var held = budget.Held;
        budget.TakeObject();
        var packets = new OggPackets(file, stream, ct);

        // Exactly its 30 bytes: one segment, so it can't span pages; starting its page and the last to end there, it is
        // the page's one packet.
        Span<byte> id = stackalloc byte[IdentificationLength];
        if (!packets.TryNext(id, out var idPacket) || idPacket.Length != IdentificationLength)
        {
            throw new AudioFormatException("The Vorbis identification header is missing or not 30 bytes.");
        }

        if (!idPacket.StartsPage || idPacket.PageGranule?.Value != 0)
        {
            throw new AudioFormatException("The Vorbis identification header doesn't have its first page alone.");
        }

        var (channels, rate, shortBlock, longBlock) = Identification(id, limits);

        if (!packets.TryNext([], out var comment))
        {
            throw new AudioFormatException("The Vorbis comment header is missing.");
        }

        if (!comment.StartsPage)
        {
            throw new AudioFormatException("The Vorbis comment header doesn't start its page.");
        }

        // Null where the setup ends on the same page, which then gives the granule (checked below).
        if (comment.PageGranule != null && comment.PageGranule.Value.Value != 0)
        {
            throw new AudioFormatException("A Vorbis header's page has a granule other than 0.");
        }

        CheckComment(packets.BytesOf(comment.Start), ct);

        if (!packets.TryNext([], out var setupPacket))
        {
            throw new AudioFormatException("The Vorbis setup header is missing.");
        }

        if (setupPacket.PageGranule?.Value != 0)
        {
            throw new AudioFormatException("The Vorbis setup header doesn't end its page, at granule 0.");
        }

        var setupBytes = budget.Array<byte>(setupPacket.Length);
        packets.MoveTo(setupPacket.Start);
        packets.TryNext(setupBytes, out _);

        if (!packets.TryNext([], out var firstAudio))
        {
            throw new AudioFormatException("The Vorbis stream has no audio.");
        }

        if (!firstAudio.StartsPage)
        {
            throw new AudioFormatException("The first Vorbis audio packet doesn't start its page.");
        }

        var parts = Setup(setupBytes, channels, budget, ct);
        budget.Free(setupBytes);
        budget.Give(1, SourceBudget.ObjectBytes);

        // The setup itself and its five read-only views.
        budget.Take(6, SourceBudget.ObjectBytes);
        return new VorbisSetup(channels, rate, shortBlock, longBlock, parts.Codebooks, parts.Floors, parts.Residues,
            parts.Mappings, parts.Modes, firstAudio.Start, budget.Held - held);
    }

    /// <summary>Walks the comment header's fields (Vorbis I §5.2.1) without keeping them: the signature, the vendor
    /// string, the comments, each by its length, then the framing bit.</summary>
    private static void CheckComment(OggPackets.PacketBytes bytes, CancellationToken ct)
    {
        Span<byte> field = stackalloc byte[7];
        if (!bytes.TryRead(field) || !field.SequenceEqual("\x03vorbis"u8))
        {
            throw new AudioFormatException("The Vorbis comment header's signature is wrong.");
        }

        if (!bytes.TryRead(field[..4]) || !bytes.TrySkip(BinaryPrimitives.ReadUInt32LittleEndian(field)) ||
            !bytes.TryRead(field[..4]))
        {
            throw new AudioFormatException("The Vorbis comment header ends inside its vendor string.");
        }

        var comments = BinaryPrimitives.ReadUInt32LittleEndian(field);
        for (var i = 0u; i < comments; i++)
        {
            if (i > 0 && i % 65536 == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            if (!bytes.TryRead(field[..4]) || !bytes.TrySkip(BinaryPrimitives.ReadUInt32LittleEndian(field)))
            {
                throw new AudioFormatException("The Vorbis comment header ends inside its comments.");
            }
        }

        if (!bytes.TryRead(field[..1]) || (field[0] & 1) == 0)
        {
            throw new AudioFormatException("The Vorbis comment header's framing bit isn't set.");
        }
    }

    private static (int Channels, SampleRate Rate, int Short, int Long) Identification(ReadOnlySpan<byte> id, AudioOpenLimits limits)
    {
        if (!id.StartsWith("\x01vorbis"u8))
        {
            throw new AudioFormatException("The Vorbis identification header's signature is wrong.");
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(id[7..]) != 0)
        {
            throw new AudioFormatException("The Vorbis version isn't 0.");
        }

        int channels = id[11];
        var hertz = BinaryPrimitives.ReadUInt32LittleEndian(id[12..]);
        var shortExponent = id[28] & 0x0F;
        var longExponent = id[28] >> 4;
        if (channels == 0 || hertz == 0)
        {
            throw new AudioFormatException("The Vorbis stream has no channels or no rate.");
        }

        if (shortExponent is < 6 or > 13 || longExponent is < 6 or > 13 || shortExponent > longExponent)
        {
            throw new AudioFormatException("The Vorbis block sizes aren't valid.");
        }

        if ((id[29] & 1) == 0)
        {
            throw new AudioFormatException("The Vorbis identification header's framing bit isn't set.");
        }

        if (channels > limits.MostChannels)
        {
            throw new AudioLimitException(AudioLimit.Channels, $"The Vorbis stream has {channels} channels.");
        }

        if (!SampleRate.TryOf(hertz, out var rate))
        {
            throw new AudioLimitException(AudioLimit.SampleRate, $"The Vorbis stream's rate is {hertz} Hz.");
        }

        return (channels, rate, 1 << shortExponent, 1 << longExponent);
    }

    private readonly record struct Parts(Codebook[] Codebooks, Floor1[] Floors, Residue[] Residues, Mapping[] Mappings,
        Mode[] Modes);

    private static Parts Setup(byte[] packet, int channels, SourceBudget budget, CancellationToken ct)
    {
        if (!packet.AsSpan().StartsWith("\x05vorbis"u8))
        {
            throw new AudioFormatException("The Vorbis setup header's signature is wrong.");
        }

        var reader = new BitReader(packet.AsSpan(7));

        var codebooks = budget.References<Codebook>(Header.Read(ref reader, 8) + 1);
        for (var i = 0; i < codebooks.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            codebooks[i] = Codebook.Read(ref reader, budget, ct);
        }

        var times = Header.Read(ref reader, 6) + 1;
        for (var i = 0; i < times; i++)
        {
            if (Header.Read(ref reader, 16) != 0)
            {
                throw new AudioFormatException("A Vorbis time-domain transform isn't 0.");
            }
        }

        var floors = budget.References<Floor1>(Header.Read(ref reader, 6) + 1);
        for (var i = 0; i < floors.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var type = Header.Read(ref reader, 16);
            floors[i] = type switch
            {
                0 => throw new AudioUnsupportedException("Vorbis floor 0"),
                1 => Floor1.Read(ref reader, codebooks.Length, budget),
                _ => throw new AudioFormatException($"A Vorbis floor has type {type}."),
            };
        }

        var residues = budget.References<Residue>(Header.Read(ref reader, 6) + 1);
        for (var i = 0; i < residues.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var type = (int)Header.Read(ref reader, 16);
            if (type > 2)
            {
                throw new AudioFormatException($"A Vorbis residue has type {type}.");
            }

            residues[i] = Residue.Read(ref reader, type, codebooks, budget);
        }

        var mappings = budget.References<Mapping>(Header.Read(ref reader, 6) + 1);
        for (var i = 0; i < mappings.Length; i++)
        {
            mappings[i] = Mapping.Read(ref reader, channels, floors.Length, residues.Length, budget);
        }

        var modes = budget.Array<Mode>(Header.Read(ref reader, 6) + 1);
        for (var i = 0; i < modes.Length; i++)
        {
            var longBlockFlag = Header.ReadFlag(ref reader);
            if (Header.Read(ref reader, 16) != 0 || Header.Read(ref reader, 16) != 0)
            {
                throw new AudioFormatException("A Vorbis mode's window or transform type isn't 0.");
            }

            var mapping = (int)Header.Read(ref reader, 8);
            if (mapping >= mappings.Length)
            {
                throw new AudioFormatException("A Vorbis mode names a mapping that doesn't exist.");
            }

            modes[i] = new Mode(longBlockFlag, mapping);
        }

        if (!Header.ReadFlag(ref reader))
        {
            throw new AudioFormatException("The Vorbis setup header's framing bit isn't set.");
        }

        return new Parts(codebooks, floors, residues, mappings, modes);
    }
}
