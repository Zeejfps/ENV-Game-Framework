using System.Buffers.Binary;
using ZGF.Audio.Decoding;

namespace ZGF.Audio.Tests;

public class WavTests
{
    private static AudioOpen Open(byte[] bytes, AudioOpenLimits? limits = null)
    {
        return AudioOpener.Open(bytes, limits ?? AudioOpenLimits.Default, CancellationToken.None);
    }

    private static float[] ReadAll(AudioSource source)
    {
        var decoder = source.NewDecoder();
        var all = new float[source.Frames * source.Channels];
        var at = 0;
        while (true)
        {
            var read = decoder.Read(all.AsSpan(at * source.Channels, Math.Min(100, (int)source.Frames - at) * source.Channels));
            if (read == 0)
            {
                return all;
            }

            at += read;
        }
    }

    [Fact]
    public void Pcm16_reads_its_samples_and_header()
    {
        var source = Wav.Open(Wav.Pcm16(44_100, 2, [0f, 0.5f, -0.5f, -1f, 0.25f, 0f]));
        Assert.Equal(AudioFormat.Wav, source.Format);
        Assert.Equal(2, source.Channels);
        Assert.Equal(44_100, source.Rate.Hertz);
        Assert.Equal(3, source.Frames);
        Assert.True(source.Gapless);
        Assert.Equal([0f, 0.5f, -0.5f, -1f, 0.25f, 0f], ReadAll(source));
    }

    [Theory]
    [InlineData(8, new byte[] { 0x80, 0xC0, 0x00 }, new[] { 0f, 0.5f, -1f })]
    [InlineData(24, new byte[] { 0, 0, 0x40, 0, 0, 0x80 }, new[] { 0.5f, -1f })]
    [InlineData(32, new byte[] { 0, 0, 0, 0x40, 0, 0, 0, 0x80 }, new[] { 0.5f, -1f })]
    public void Other_pcm_depths_read_as_floats(int bits, byte[] data, float[] expected)
    {
        var source = Wav.Open(Wav.File(Wav.Fmt(1, 1, 8000, bits), data));
        Assert.Equal(expected, ReadAll(source));
    }

    [Fact]
    public void Float_reads_nan_as_zero_and_infinity_as_full_scale()
    {
        var source = Wav.Open(Wav.Float32(8000, 1, [0.25f, float.NaN, float.PositiveInfinity, float.NegativeInfinity]));
        Assert.Equal([0.25f, 0f, 1f, -1f], ReadAll(source));
    }

    [Fact]
    public void Float64_reads()
    {
        var data = new byte[16];
        BinaryPrimitives.WriteDoubleLittleEndian(data, 0.75);
        BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(8), -0.125);
        Assert.Equal([0.75f, -0.125f], ReadAll(Wav.Open(Wav.File(Wav.Fmt(3, 1, 8000, 64), data))));
    }

    [Fact]
    public void Unknown_chunks_are_skipped_odd_ones_padded()
    {
        var bytes = Wav.File(Wav.Fmt(1, 1, 8000, 16), [0, 0x40], ("LIST", [1, 2, 3]));
        Assert.Equal([0.5f], ReadAll(Wav.Open(bytes)));
    }

    [Fact]
    public void Extensible_folds_five_one_to_stereo_without_the_lfe()
    {
        // FL FR FC LFE BL BR.
        var bytes = Wav.File(Wav.Extensible(6, 48_000, 16, 0x3F), new byte[12]);
        var source = Wav.Open(bytes);
        var stereo = new float[2];
        source.Fold.Fold([0f, 0f, 0f, 1f, 0f, 0f], 1, stereo);
        Assert.Equal([0f, 0f], stereo);
        source.Fold.Fold([0f, 0f, 1f, 0f, 0f, 0f], 1, stereo);
        Assert.Equal(0.7071f, stereo[0], 3);
        Assert.Equal(0.7071f, stereo[1], 3);
        source.Fold.Fold([1f, 0f, 0f, 0f, 0f, 0.5f], 1, stereo);
        Assert.Equal(1f, stereo[0], 3);
        Assert.Equal(0.3536f, stereo[1], 3);
    }

    [Fact]
    public void Truncated_data_plays_what_is_there()
    {
        var bytes = Wav.Pcm16(8000, 1, [0.5f, 0.5f, 0.5f, 0.5f]);
        var cut = bytes[..^3];
        var source = Wav.Open(cut);
        Assert.Equal(2, source.Frames);
        Assert.True(source.Truncated);
        Assert.False(source.Gapless);
        Assert.False(Wav.Open(bytes).Truncated);
    }

    [Fact]
    public void Float_samples_past_full_scale_are_held_at_it()
    {
        var source = Wav.Open(Wav.Float32(8000, 1, [float.MaxValue, -3f, 1.5f]));
        Assert.Equal([1f, -1f, 1f], ReadAll(source));
    }

    [Fact]
    public void Limits_outside_what_the_engine_plays_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new AudioOpener(AudioOpenLimits.Default with { MostChannels = 9 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AudioOpener(AudioOpenLimits.Default with { MostBytes = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => AudioEngine.Start(new AudioEngineOptions
        {
            OpenLimits = AudioOpenLimits.Default with { MostChannels = 0 },
            Output = OutputChoice.None,
        }));
    }

    [Fact]
    public async Task A_cancelled_open_throws()
    {
        var opener = new AudioOpener(AudioOpenLimits.Default);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            opener.OpenAsync(Wav.Pcm16(8000, 1, [0f]), new CancellationToken(canceled: true)));
    }

    [Fact]
    public void Multichannel_without_a_mask_is_unsupported()
    {
        var open = Open(Wav.File(Wav.Fmt(1, 4, 8000, 16), new byte[8]));
        Assert.IsType<AudioOpen.Unsupported>(open);
    }

    [Theory]
    [InlineData(2, "ADPCM WAV")]
    [InlineData(7, "µ-law WAV")]
    [InlineData(6, "A-law WAV")]
    public void Compressed_wavs_are_unsupported(ushort tag, string name)
    {
        var open = Open(Wav.File(Wav.Fmt(tag, 1, 8000, 4), new byte[4]));
        Assert.Equal(name, Assert.IsType<AudioOpen.Unsupported>(open).Format);
    }

    [Fact]
    public void Data_before_fmt_is_malformed()
    {
        var bytes = Wav.Riff(("data", new byte[4]), ("fmt ", Wav.Fmt(1, 1, 8000, 16)));
        Assert.IsType<AudioOpen.Malformed>(Open(bytes));
    }

    [Fact]
    public void A_chunk_past_the_file_is_malformed()
    {
        var bytes = Wav.Riff(("fmt ", Wav.Fmt(1, 1, 8000, 16)), ("junk", new byte[8]), ("data", new byte[4]));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12 + 8 + 16 + 4), 1000);
        Assert.IsType<AudioOpen.Malformed>(Open(bytes));
    }

    [Fact]
    public void Inconsistent_block_align_is_malformed()
    {
        var fmt = Wav.Fmt(1, 2, 8000, 16);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(12), 3);
        Assert.IsType<AudioOpen.Malformed>(Open(Wav.File(fmt, new byte[4])));
    }

    [Fact]
    public void Limits_are_too_large()
    {
        Assert.Equal(AudioLimit.SampleRate,
            Assert.IsType<AudioOpen.TooLarge>(Open(Wav.Pcm16(200_000, 1, [0f]))).Limit);
        Assert.Equal(AudioLimit.Channels,
            Assert.IsType<AudioOpen.TooLarge>(Open(Wav.File(Wav.Fmt(1, 9, 8000, 16), new byte[18]))).Limit);
        Assert.Equal(AudioLimit.Duration,
            Assert.IsType<AudioOpen.TooLarge>(Open(Wav.Pcm16(8000, 1, new float[9000]),
                AudioOpenLimits.Default with { Longest = TimeSpan.FromSeconds(1) })).Limit);
    }

    [Fact]
    public async Task The_opener_refuses_files_past_its_size_before_reading_them()
    {
        var opener = new AudioOpener(AudioOpenLimits.Default with { MostBytes = 10 });
        var open = await opener.OpenAsync(new byte[11]);
        Assert.Equal(AudioLimit.CompressedSize, Assert.IsType<AudioOpen.TooLarge>(open).Limit);
    }

    [Fact]
    public async Task The_opener_copies_the_bytes()
    {
        var bytes = Wav.Pcm16(8000, 1, [0.5f]);
        var opener = new AudioOpener(AudioOpenLimits.Default);
        var open = await opener.OpenAsync(bytes);
        Array.Clear(bytes);
        var source = Assert.IsType<AudioOpen.Opened>(open).Source;
        Assert.Equal([0.5f], ReadAll(source));
    }

    [Theory]
    [InlineData(new byte[] { 0x49, 0x44, 0x33, 4, 0 }, "Mp3")]
    [InlineData(new byte[] { 0xFF, 0xFB, 0x90, 0x64 }, "Mp3")]
    [InlineData(new byte[] { 0x66, 0x4C, 0x61, 0x43 }, "Flac")]
    [InlineData(new byte[] { 0x4D, 0x54, 0x68, 0x64 }, "Midi")]
    [InlineData(new byte[] { 0x52, 0x46, 0x36, 0x34 }, "Rf64")]
    [InlineData(new byte[] { 1, 2, 3, 4, 5 }, "Unknown")]
    public void Files_are_known_by_their_first_bytes(byte[] bytes, string kind)
    {
        Assert.Equal(kind, AudioIdentify.Of(bytes).ToString());
    }

    [Fact]
    public void Ogg_is_known_by_its_first_packet()
    {
        var page = new byte[27 + 1 + 8];
        "OggS"u8.CopyTo(page);
        page[26] = 1;
        page[27] = 8;
        page[28] = 1;
        "vorbis"u8.CopyTo(page.AsSpan(29));
        Assert.Equal(AudioKind.Vorbis, AudioIdentify.Of(page));
        "OpusHead"u8.CopyTo(page.AsSpan(28));
        Assert.Equal(AudioKind.Opus, AudioIdentify.Of(page));
    }

    [Fact]
    public void Mp3_is_recognised_and_not_yet_played()
    {
        Assert.Equal("MP3", Assert.IsType<AudioOpen.Unsupported>(Open([0x49, 0x44, 0x33, 4, 0, 0, 0, 0, 0, 0])).Format);
    }
}
