using ZGF.Audio.Engine;
using ZGF.Audio.Output;
using ZGF.Audio.Signal;

namespace ZGF.Audio;

/// <summary>What the engine has counted since it started.</summary>
/// <param name="Starved">Times a playing voice had nothing ready when the output asked.</param>
/// <param name="Clamped">Samples past ±1 the mix clamped.</param>
public sealed record AudioCounters(long Starved, long Clamped);

/// <summary>Plays sounds. Made and used on one thread (the engine's, usually the UI's): every call but
/// <see cref="Opener"/>'s on it. Commands take effect at the output's next render; what voices and the output are doing
/// changes only in <see cref="Update"/>, called once a frame.</summary>
public sealed class AudioEngine : IDisposable
{
    private const double RingSeconds = 0.5;
    private const double TightRingSeconds = 0.25;

    private readonly AudioEngineOptions _options;
    private readonly int _id;
    private readonly VoiceChannel[] _channels;
    private readonly Slot[] _slots;
    private readonly Mixer _mixer;
    private readonly DecodeWorker _worker;
    private readonly OutputControl _control;
    private readonly TripleBuffer<OutputReport> _outputReports = new();
    private readonly MixerCounters _counters = new();
    private readonly Dictionary<(int From, int To), int> _tablesInUse = new();
    private readonly AutoResetEvent _workerWake = new(false);
    private readonly AutoResetEvent _controlWake = new(false);
    private readonly Thread? _workerThread;
    private readonly Thread? _controlThread;
    private volatile bool _stopping;
    private long _bytesHeld;
    private long _freed;
    private bool _disposed;

    private AudioEngine(AudioEngineOptions options, IOutputs outputs, bool threaded)
    {
        options.Validate();
        _options = options;
        _id = Random.Shared.Next(1, int.MaxValue);
        Opener = new AudioOpener(options.OpenLimits);
        _channels = new VoiceChannel[options.Voices];
        _slots = new Slot[options.Voices];
        for (var i = 0; i < _channels.Length; i++)
        {
            _channels[i] = new VoiceChannel();
            _slots[i] = new Slot();
        }

        _mixer = new Mixer(_channels, () => _workerWake.Set(), _counters);
        _worker = new DecodeWorker(_channels, _mixer.TakeDirty);
        var silent = options.WhenSilent == WhenSilent.RunOn ? new NullOutputs() : null;
        _control = new OutputControl(_mixer, outputs, silent, options.Time, options.IdleRelease, _outputReports);
        if (threaded)
        {
            _workerThread = new Thread(RunWorker) { IsBackground = true, Name = "zgf-audio-decode" };
            _controlThread = new Thread(RunControl) { IsBackground = true, Name = "zgf-audio-control" };
            _workerThread.Start();
            _controlThread.Start();
        }
    }

    /// <summary>Opens sources for this engine, within its limits. Any thread may use it.</summary>
    public AudioOpener Opener { get; }

    /// <summary>The output as of the last <see cref="Update"/>.</summary>
    public AudioOutputState Output { get; private set; } = new AudioOutputState.Idle();

    /// <summary>The counts as of the last <see cref="Update"/>.</summary>
    public AudioCounters Counters { get; private set; } = new(0, 0);

    /// <summary>Memory voices hold now, against <see cref="AudioEngineOptions.BudgetBytes"/>.</summary>
    public long BytesHeld => _bytesHeld;

    internal Mixer Mixer => _mixer;

    internal OutputControl Control => _control;

    /// <summary>Starts an engine. Never throws for want of a device: without one, <see cref="Output"/> says so and
    /// voices wait (or run on silently, as <see cref="AudioEngineOptions.WhenSilent"/> says).</summary>
    public static AudioEngine Start(AudioEngineOptions options)
    {
        var outputs = options.Output switch
        {
            OutputChoice.System => SystemOutputs.ForThisPlatform(),
            OutputChoice.None => new NullOutputs(),
            _ => throw new ArgumentOutOfRangeException(nameof(options), options.Output, null),
        };
        return new AudioEngine(options, outputs, threaded: true);
    }

    /// <summary>An engine whose threads are the test's: it calls <see cref="Step"/> for the worker and control.</summary>
    internal static AudioEngine Stepped(AudioEngineOptions options, IOutputs outputs)
    {
        return new AudioEngine(options, outputs, threaded: false);
    }

    /// <summary>Runs the control thread's and the worker's work once each, on the calling thread.</summary>
    internal void Step()
    {
        _control.Step();
        _worker.Step();
    }

    public PlayResult Play(AudioSource source, PlayOptions? options = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        options ??= PlayOptions.Default;
        var slotIndex = FreeSlot();
        if (slotIndex < 0)
        {
            return new PlayResult.NoVoiceFree();
        }

        var rate = OutputRate();
        var needed = BytesFor(source, rate, RingSeconds, out var blocks);
        var left = _options.BudgetBytes - _bytesHeld;
        if (needed > left || _bytesHeld + needed > _options.BudgetBytes / 2)
        {
            // Past half the budget rings shrink to a quarter second each.
            needed = BytesFor(source, rate, TightRingSeconds, out blocks);
        }

        if (needed > left)
        {
            return new PlayResult.OverBudget(needed, left);
        }

        var slot = _slots[slotIndex];
        var channel = _channels[slotIndex];
        slot.Play++;
        slot.Source = source;
        slot.Bytes = needed;
        slot.Table = (source.Rate.Hertz, rate);
        slot.Terminal = false;
        slot.Freed = false;
        slot.State = new VoiceState.Starting();
        _bytesHeld += needed;
        HoldTable(slot.Table, +1);

        var startAt = Math.Min(source.Rate.FrameAt(options.StartAt), source.Frames);
        channel.Setup = new VoiceSetup(slot.Play, source, new Ring(blocks), options.Loop, startAt, slot.Wanted.Seek);
        slot.Wanted.Play = slot.Play;
        slot.Wanted.Transport = Transport.Playing;
        slot.Wanted.Gain = options.Gain.Value;
        slot.Wanted.Pan = options.Pan.Value;
        Publish(slotIndex);
        _controlWake.Set();
        return new PlayResult.Started(new Voice(_id, slotIndex, slot.Play));
    }

    public void Pause(Voice voice) => Change(voice, (ref Wanted w) => w.Transport = w.Transport == Transport.Stopped ? Transport.Stopped : Transport.Paused);

    public void Resume(Voice voice) => Change(voice, (ref Wanted w) => w.Transport = w.Transport == Transport.Stopped ? Transport.Stopped : Transport.Playing);

    public void Stop(Voice voice) => Change(voice, (ref Wanted w) => w.Transport = Transport.Stopped);

    public void SetGain(Voice voice, Gain gain) => Change(voice, (ref Wanted w) => w.Gain = gain.Value);

    public void SetPan(Voice voice, Pan pan) => Change(voice, (ref Wanted w) => w.Pan = pan.Value);

    /// <summary>Moves the voice to <paramref name="to"/> into its source, clamped to the source. Playing, it fades out,
    /// moves and fades in; paused, it stays paused there.</summary>
    public void Seek(Voice voice, TimeSpan to)
    {
        var slot = Owned(voice);
        if (slot == null)
        {
            return;
        }

        var frame = Math.Min(slot.Source!.Rate.FrameAt(to), slot.Source.Frames);
        Change(voice, (ref Wanted w) =>
        {
            w.Seek++;
            w.SeekTo = frame;
        });
    }

    /// <summary>What <paramref name="voice"/> is doing, as of the last <see cref="Update"/>.</summary>
    public VoiceState State(Voice voice)
    {
        return Owned(voice)?.State ?? new VoiceState.Gone();
    }

    /// <summary>Takes in what the audio threads said since the last call: every voice's state, the output's, the counts,
    /// and which voices' slots are free again.</summary>
    public void Update()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_outputReports.TryTake())
        {
            Output = OutputState(_outputReports.Front);
        }

        Counters = new AudioCounters(Interlocked.Read(ref _counters.Starved), Interlocked.Read(ref _counters.Clamped));
        for (var i = 0; i < _slots.Length; i++)
        {
            var slot = _slots[i];
            if (slot.Play == 0 || slot.Freed)
            {
                continue;
            }

            var channel = _channels[i];
            var terminal = Interlocked.Read(ref channel.TerminalWord);
            if (!slot.Terminal && terminal >> 2 == slot.Play)
            {
                slot.Terminal = true;
                slot.State = (int)(terminal & 3) == Engine.Terminal.Failed
                    ? new VoiceState.Failed(Volatile.Read(ref channel.Why) ?? "The sound couldn't play on.")
                    : new VoiceState.Ended();
            }

            if (slot.Terminal)
            {
                if (Volatile.Read(ref channel.MixerDone) == slot.Play && Volatile.Read(ref channel.WorkerDone) == slot.Play)
                {
                    Free(slot);
                }

                continue;
            }

            if (channel.Reports.TryTake() && channel.Reports.Front.Play == slot.Play)
            {
                slot.State = StateOf(channel.Reports.Front, slot.Source!);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stopping = true;
        _workerWake.Set();
        _controlWake.Set();
        _controlThread?.Join(TimeSpan.FromSeconds(3));
        _workerThread?.Join(TimeSpan.FromSeconds(3));
        if (_controlThread == null)
        {
            _control.Shutdown();
        }
    }

    private void RunWorker()
    {
        while (!_stopping)
        {
            if (!_worker.Step())
            {
                _workerWake.WaitOne(50);
            }
        }
    }

    private void RunControl()
    {
        while (!_stopping)
        {
            _control.Step();
            _controlWake.WaitOne(20);
        }

        _control.Shutdown();
    }

    private delegate void Edit(ref Wanted wanted);

    private void Change(Voice voice, Edit edit)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var slot = Owned(voice);
        if (slot == null || slot.Terminal)
        {
            return;
        }

        edit(ref slot.Wanted);
        Publish(voice.Slot);
    }

    private void Publish(int slotIndex)
    {
        var channel = _channels[slotIndex];
        channel.Wants.Back = _slots[slotIndex].Wanted;
        channel.Wants.Publish();
        _controlWake.Set();
    }

    /// <summary>The slot <paramref name="voice"/> names, or null if it names none of this engine's now.</summary>
    private Slot? Owned(Voice voice)
    {
        if (voice.Engine != _id || voice.Slot < 0 || voice.Slot >= _slots.Length || _slots[voice.Slot].Play != voice.Generation)
        {
            return null;
        }

        return _slots[voice.Slot];
    }

    /// <summary>The free slot freed longest ago, or −1.</summary>
    private int FreeSlot()
    {
        var best = -1;
        for (var i = 0; i < _slots.Length; i++)
        {
            var slot = _slots[i];
            if (slot.Play != 0 && !slot.Freed)
            {
                continue;
            }

            if (best < 0 || slot.FreedAt < _slots[best].FreedAt)
            {
                best = i;
            }
        }

        return best;
    }

    private void Free(Slot slot)
    {
        slot.Freed = true;
        slot.FreedAt = ++_freed;
        _bytesHeld -= slot.Bytes;
        slot.Bytes = 0;
        HoldTable(slot.Table, -1);
    }

    private void HoldTable((int From, int To) pair, int by)
    {
        if (pair.From == pair.To)
        {
            return;
        }

        var count = _tablesInUse.GetValueOrDefault(pair) + by;
        if (count <= 0)
        {
            _tablesInUse.Remove(pair);
        }
        else
        {
            _tablesInUse[pair] = count;
        }
    }

    private long BytesFor(AudioSource source, int rate, double seconds, out int blocks)
    {
        blocks = Math.Max(2, (int)Math.Ceiling(seconds * rate / Block.MostFrames));
        var ring = (long)blocks * Block.MostFrames * 2 * sizeof(float);
        var pair = (source.Rate.Hertz, rate);
        var table = _tablesInUse.ContainsKey(pair) ? 0 : ResampleTable.BytesFor(pair.Item1, pair.Item2);
        return ring + source.DecoderBytes + table;
    }

    private int OutputRate()
    {
        return Output is AudioOutputState.Running running ? running.Rate.Hertz : _mixer.Rate;
    }

    private static VoiceState StateOf(in Report report, AudioSource source)
    {
        var at = source.Rate.Duration(report.Frame);
        return report.Heard switch
        {
            Heard.Starting => new VoiceState.Starting(),
            Heard.Playing => new VoiceState.Playing(at),
            Heard.Paused => new VoiceState.Paused(at),
            Heard.Seeking => new VoiceState.Seeking(at),
            _ => throw new ArgumentOutOfRangeException(nameof(report), report.Heard, null),
        };
    }

    private static AudioOutputState OutputState(in OutputReport report)
    {
        return report.Kind switch
        {
            OutputKind.Idle => new AudioOutputState.Idle(),
            OutputKind.Opening => new AudioOutputState.Opening(),
            OutputKind.Running => new AudioOutputState.Running(report.Device ?? "", SampleRate.Of(report.Rate), report.Latency),
            OutputKind.Lost => new AudioOutputState.Lost(),
            OutputKind.NoDevice => new AudioOutputState.NoDevice(report.Why ?? ""),
            OutputKind.Failed => new AudioOutputState.Failed(report.Why ?? ""),
            _ => throw new ArgumentOutOfRangeException(nameof(report), report.Kind, null),
        };
    }

    private sealed class Slot
    {
        public int Play;
        public Wanted Wanted;
        public AudioSource? Source;
        public VoiceState State = new VoiceState.Gone();
        public long Bytes;
        public (int From, int To) Table;
        public bool Terminal;
        public bool Freed;
        public long FreedAt;
    }
}
