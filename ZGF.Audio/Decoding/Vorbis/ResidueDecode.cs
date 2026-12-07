namespace ZGF.Audio.Decoding.Vorbis;

/// <summary>A residue's part in decoding a packet: reading the spectral residue of a submap's channels.</summary>
internal sealed partial class Residue
{
    /// <summary>Decodes the residue of one submap's channels (Vorbis I §8.6, as libvorbis res0.c reads it) into the
    /// first <paramref name="half"/> values of each of their <paramref name="spectra"/>, zeroing them first. Channels
    /// marked in <paramref name="skip"/> are not decoded (types 0 and 1); type 2 decodes all its channels together
    /// unless every one is skipped. Running out of packet, or a classword naming no classes, stops it, keeping what was
    /// decoded.</summary>
    public void Decode(ref BitReader reader, IReadOnlyList<Codebook> books, float[][] spectra, ReadOnlySpan<int> channels,
        ReadOnlySpan<bool> skip, int half, ResidueScratch scratch)
    {
        foreach (var c in channels)
        {
            spectra[c].AsSpan(0, half).Clear();
        }

        if (Type == 2)
        {
            foreach (var s in skip)
            {
                if (!s)
                {
                    // One vector across the channels, value i of it in channel i % count at i / count.
                    DecodePartitions(ref reader, books, spectra, channels, vectors: 1, half * channels.Length, scratch);
                    return;
                }
            }

            return;
        }

        var decoded = 0;
        for (var j = 0; j < channels.Length; j++)
        {
            if (!skip[j])
            {
                scratch.Which[decoded++] = channels[j];
            }
        }

        if (decoded > 0)
        {
            DecodePartitions(ref reader, books, spectra, scratch.Which.AsSpan(0, decoded), decoded, half, scratch);
        }
    }

    // The partitions of `vectors` vectors of `size` values (Vorbis I §8.6.2): per pass, per group of partitions, each
    // vector's classword first on pass 0, then each partition's vector of each pass's book added in.
    private void DecodePartitions(ref BitReader reader, IReadOnlyList<Codebook> books, float[][] spectra,
        ReadOnlySpan<int> channels, int vectors, int size, ResidueScratch scratch)
    {
        var end = Math.Min(End, size);
        var partitions = (end - Begin) / PartitionSize;
        if (end <= Begin || partitions <= 0)
        {
            return;
        }

        var classbook = books[Classbook];
        var perWord = classbook.Dimensions;
        var classes = scratch.Classes;
        for (var pass = 0; pass < Stages; pass++)
        {
            var partition = 0;
            while (partition < partitions)
            {
                if (pass == 0)
                {
                    for (var v = 0; v < vectors; v++)
                    {
                        if (!classbook.TryDecode(ref reader, out var word) || word >= Classwords)
                        {
                            return;
                        }

                        for (var i = perWord - 1; i >= 0; i--)
                        {
                            if (partition + i < partitions)
                            {
                                classes[v * partitions + partition + i] = word % Classifications;
                            }

                            word /= Classifications;
                        }
                    }
                }

                for (var i = 0; i < perWord && partition < partitions; i++, partition++)
                {
                    for (var v = 0; v < vectors; v++)
                    {
                        // A pass with no book, or an empty one (libvorbis' vorbis_book_decodev*_add take that as
                        // success), adds nothing.
                        var book = Books[classes[v * partitions + partition]][pass];
                        if (book < 0 || books[book].IsEmpty)
                        {
                            continue;
                        }

                        var offset = Begin + partition * PartitionSize;
                        var ok = Type switch
                        {
                            0 => AddInterleaved(ref reader, books[book], spectra[channels[v]].AsSpan(offset, PartitionSize), scratch.Entries),
                            1 => AddInOrder(ref reader, books[book], spectra[channels[v]].AsSpan(offset, PartitionSize)),
                            2 => AddAcross(ref reader, books[book], spectra, channels, offset, PartitionSize),
                            _ => throw new InvalidOperationException($"A Vorbis residue of type {Type} was read."),
                        };
                        if (!ok)
                        {
                            return;
                        }
                    }
                }
            }
        }
    }

    // Format 0: a partition of n values as n/dimensions vectors, the i-th vector's j-th value at i + j·step. Like
    // libvorbis, a partition the packet ends inside adds nothing.
    private static bool AddInterleaved(ref BitReader reader, Codebook book, Span<float> target, int[] entries)
    {
        var dimensions = book.Dimensions;
        var step = target.Length / dimensions;
        for (var i = 0; i < step; i++)
        {
            if (!book.TryDecode(ref reader, out entries[i]))
            {
                return false;
            }
        }

        for (var i = 0; i < step; i++)
        {
            var values = book.ValuesOf(entries[i]);
            for (var j = 0; j < dimensions; j++)
            {
                target[i + j * step] += values[j];
            }
        }

        return true;
    }

    // Format 1: vectors one after another, the last cut to the partition.
    private static bool AddInOrder(ref BitReader reader, Codebook book, Span<float> target)
    {
        var i = 0;
        while (i < target.Length)
        {
            if (!book.TryDecode(ref reader, out var entry))
            {
                return false;
            }

            var values = book.ValuesOf(entry);
            for (var j = 0; j < values.Length && i < target.Length; j++)
            {
                target[i++] += values[j];
            }
        }

        return true;
    }

    // Format 2, as libvorbis' vorbis_book_decodevv_add lays it: the partition at `offset` of the vector across the
    // channels covers each channel's values from offset/count to (offset + n)/count, channel by channel within each.
    // Where offset or n isn't a whole number of rounds of the channels that differs from §8.6.2's flat vector; files
    // are made for libvorbis.
    private static bool AddAcross(ref BitReader reader, Codebook book, float[][] spectra, ReadOnlySpan<int> channels,
        int offset, int n)
    {
        var count = channels.Length;
        var i = offset / count;
        var last = (offset + n) / count;
        var channel = 0;
        while (i < last)
        {
            if (!book.TryDecode(ref reader, out var entry))
            {
                return false;
            }

            var values = book.ValuesOf(entry);
            for (var j = 0; j < values.Length && i < last; j++)
            {
                spectra[channels[channel]][i] += values[j];
                if (++channel == count)
                {
                    channel = 0;
                    i++;
                }
            }
        }

        return true;
    }
}

/// <summary>A decoder's scratch for residues, sized for its stream's channels and long block.</summary>
internal sealed class ResidueScratch
{
    public ResidueScratch(int channels, int longBlock)
    {
        var most = channels * (longBlock / 2);
        Classes = new int[most];
        Entries = new int[most];
        Which = new int[channels];
    }

    /// <summary>The memory it holds, array by array (see <see cref="VorbisDecoder.BytesFor"/>).</summary>
    public static long BytesFor(int channels, int longBlock)
    {
        var most = (long)channels * (longBlock / 2);
        return SourceBudget.ObjectBytes + 2 * VorbisDecoder.Bytes(most, sizeof(int)) + VorbisDecoder.Bytes(channels, sizeof(int));
    }

    /// <summary>Per decoded vector, per partition, its classification.</summary>
    public int[] Classes { get; }

    public int[] Entries { get; }

    public int[] Which { get; }
}
