using ZGF.Audio.Decoding;
using ZGF.Audio.Decoding.Ogg;

namespace ZGF.Audio;

/// <summary>Opens sources from their bytes: what they are, from the bytes alone; their headers checked against the
/// opener's limits; at most two at a time, off the calling thread. Any thread may use it.</summary>
public sealed class AudioOpener
{
    private const int MostAtOnce = 2;

    private readonly SemaphoreSlim _turns = new(MostAtOnce, MostAtOnce);

    /// <exception cref="ArgumentOutOfRangeException">A limit is outside what the engine can play.</exception>
    public AudioOpener(AudioOpenLimits limits)
    {
        limits.Validate();
        Limits = limits;
    }

    public AudioOpenLimits Limits { get; }

    /// <summary>Opens <paramref name="bytes"/>. They are copied once this open's turn comes (at most two opens hold a
    /// copy at once), so the caller must leave them unchanged until the task completes, and may change them after.</summary>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
    public async Task<AudioOpen> OpenAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct = default)
    {
        if (bytes.Length > Limits.MostBytes)
        {
            return new AudioOpen.TooLarge(AudioLimit.CompressedSize);
        }

        await _turns.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            return await Task.Run(() => Open(bytes.ToArray(), Limits, ct), ct).ConfigureAwait(false);
        }
        finally
        {
            _turns.Release();
        }
    }

    /// <summary>Opens <paramref name="bytes"/>, which it keeps, on the calling thread.</summary>
    internal static AudioOpen Open(byte[] bytes, AudioOpenLimits limits, CancellationToken ct)
    {
        limits.Validate();
        ct.ThrowIfCancellationRequested();
        var kind = AudioIdentify.Of(bytes);
        try
        {
            return kind switch
            {
                AudioKind.Wav => new AudioOpen.Opened(WavSource.Open(bytes, limits, ct)),
                AudioKind.Mp3 => new AudioOpen.Unsupported("MP3"),
                AudioKind.Vorbis or AudioKind.Opus or AudioKind.OtherOgg => OpenOgg(bytes, limits, ct),
                AudioKind.Flac => new AudioOpen.Unsupported("FLAC"),
                AudioKind.Mp4 => new AudioOpen.Unsupported("MP4 audio (AAC)"),
                AudioKind.Midi => new AudioOpen.Unsupported("MIDI"),
                AudioKind.Rf64 => new AudioOpen.Unsupported("RF64"),
                AudioKind.Rifx => new AudioOpen.Unsupported("RIFX"),
                AudioKind.Unknown => new AudioOpen.Malformed("Not a sound file this can read."),
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
            };
        }
        catch (AudioUnsupportedException e)
        {
            return new AudioOpen.Unsupported(e.Format);
        }
        catch (AudioLimitException e)
        {
            return new AudioOpen.TooLarge(e.Limit);
        }
        catch (AudioFormatException e)
        {
            return new AudioOpen.Malformed(e.Message);
        }
    }

    /// <summary>Any Ogg file: its streams are found from its pages, not from its first page alone, so a Vorbis stream
    /// after another codec's is still found.</summary>
    private static AudioOpen OpenOgg(byte[] bytes, AudioOpenLimits limits, CancellationToken ct)
    {
        OggStream.FindVorbis(bytes, new SourceBudget(limits.MostSourceBytes), ct);
        return new AudioOpen.Unsupported("Ogg Vorbis");
    }
}
