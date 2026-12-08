namespace ZGF.Audio.Engine;

internal enum Transport
{
    Playing,
    Paused,
    Stopped,
}

/// <summary>What the engine's thread wants of a voice: the newest, whole, however many calls made it.</summary>
internal struct Wanted
{
    /// <summary>Which play of the slot this is; 0 while the slot has never played.</summary>
    public int Play;

    public Transport Transport;

    /// <summary>Counts seeks asked; the mixer acts on one newer than the last it applied.</summary>
    public int Seek;

    /// <summary>The newest seek's target, in source frames.</summary>
    public long SeekTo;

    public float Gain;

    public float Pan;
}

internal enum Heard
{
    Starting,
    Playing,
    Paused,
    Seeking,
}

/// <summary>What the mixer last said of a voice.</summary>
internal struct Report
{
    public int Play;

    public Heard Heard;

    /// <summary>The source frame heard, or gone to, or paused at.</summary>
    public long Frame;
}

/// <summary>What the mixer asks the decode worker of a voice: the newest.</summary>
internal struct Ask
{
    public int Play;

    /// <summary>Make blocks for this epoch, from <see cref="From"/>, at <see cref="Rate"/> Hz for
    /// <see cref="Generation"/>.</summary>
    public int Epoch;

    public int Generation;

    public int Rate;

    public long From;

    /// <summary>Once set for a play, stays set: drop the decoder and ring and say so.</summary>
    public bool Release;
}

/// <summary>How a play was set up, by the engine's thread before it published the play; read by the mixer and the
/// worker after they took it. <paramref name="SeekBase"/> is the slot's seek count as the play began: seeks up to it
/// were for earlier plays.</summary>
internal sealed record VoiceSetup(int Play, AudioSource Source, Ring Ring, long StartAt, int SeekBase)
{
    private volatile bool _loop;

    /// <summary>Whether it plays again from its start each time it ends: written by the engine's thread, as the play is
    /// sent and whenever it is asked to loop or not after, and read by the worker as it makes each block (where the
    /// source ends) and by the mixer (where a loop asked too late to run on starts it again).</summary>
    public bool Loop
    {
        get => _loop;
        set => _loop = value;
    }
}

internal static class Terminal
{
    public const int None = 0;
    public const int Ended = 1;
    public const int Failed = 2;
}

/// <summary>Everything one voice slot shares between the threads, each part with one writer and one reader.</summary>
internal sealed class VoiceChannel
{
    /// <summary>Engine → mixer.</summary>
    public readonly TripleBuffer<Wanted> Wants = new();

    /// <summary>Mixer → engine.</summary>
    public readonly TripleBuffer<Report> Reports = new();

    /// <summary>Mixer → worker.</summary>
    public readonly TripleBuffer<Ask> Asks = new();

    /// <summary>Written by the engine's thread before it publishes a play's <see cref="Wanted"/>.</summary>
    public VoiceSetup? Setup;

    /// <summary>The play that ended or failed, set once by the mixer (<see cref="Terminal"/> in the low bits, the play
    /// above them).</summary>
    public long TerminalWord;

    /// <summary>Why it failed; written before <see cref="TerminalWord"/>.</summary>
    public string? Why;

    /// <summary>The last play the mixer let go of, having asked the worker to release it.</summary>
    public int MixerDone;

    /// <summary>The last play the worker let go of: its decoder and the ring no longer touched.</summary>
    public int WorkerDone;

    public static long TerminalOf(int play, int terminal) => ((long)play << 2) | (uint)terminal;
}
