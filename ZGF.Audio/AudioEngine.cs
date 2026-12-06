using ZGF.Audio.Engine;
using ZGF.Audio.Output;
using ZGF.Audio.Signal;

namespace ZGF.Audio;

/// <summary>What the engine has counted since it started.</summary>
/// <param name="Starved">Frames a playing voice had nothing ready for when the output asked.</param>
/// <param name="Clamped">Samples past ±1 the mix clamped.</param>
public sealed record AudioCounters(long Starved, long Clamped);

/// <summary>Plays sounds. Made and used on one thread (the engine's, usually the UI's): every call but
/// <see cref="Opener"/>'s on it. What is asked (<see cref="Play"/>, <see cref="Pause"/> …) is sent in the next
/// <see cref="Update"/>, called once a frame, which also takes in what voices and the output are doing: their states
/// change there and nowhere else.</summary>
public sealed class AudioEngine : IDisposable
{
    private const double RingSeconds = 0.5;
    private const double TightRingSeconds = 0.25;
    /// <summary>The most source rates voices may play at once: each can need a table at whatever rate the output
    /// comes to, so this keeps the tables to eight through any change of output.</summary>
    private const int MostRates = 8;

    /// <summary>The slot of a voice played on a failed engine: it holds none.</summary>
    private const int NoSlot = -1;
    private const string StuckOutput = "The audio output stopped answering.";

    private readonly AudioEngineOptions _options;
    private readonly int _id;
    private readonly VoiceChannel[] _channels;
    private readonly Slot[] _slots;
    private readonly Mixer _mixer;
    private readonly DecodeWorker _worker;
    private readonly OutputControl _control;
    private readonly TripleBuffer<OutputReport> _outputReports = new();
    private readonly MixerCounters _counters = new();
    private readonly Dictionary<(int From, int To), int> _tables = new();
    private readonly AutoResetEvent _workerWake = new(false);
    private readonly AutoResetEvent _controlWake = new(false);
    private readonly Thread? _workerThread;
    private readonly Thread? _controlThread;
    private volatile bool _stopping;
    private int _inUse;
    private int _accountedRate;
    private long _bytesHeld;
    private long _freed;
    private string? _failed;
    private bool _disposed;

    private AudioEngine(AudioEngineOptions options, IOutputs outputs, bool threaded)
    {
        options.Validate();
        _options = options;
        // Not a counter: a static would be state shared by every engine. A clash needs two engines to draw the same of
        // two billion, and then only lets one take the other's handles for the voice in the same slot and generation.
        _id = Random.Shared.Next(1, int.MaxValue);
        Opener = new AudioOpener(options.OpenLimits);
        _channels = new VoiceChannel[options.Voices];
        _slots = new Slot[options.Voices];
        for (var i = 0; i < _channels.Length; i++)
        {
            _channels[i] = new VoiceChannel();
            _slots[i] = new Slot();
        }

        _mixer = new Mixer(_channels, _counters);
        _accountedRate = _mixer.Rate;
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

    /// <summary>Memory voices hold now, against <see cref="AudioEngineOptions.BudgetBytes"/>: their rings, decoders and
    /// resamplers, and the resampling tables they share, each once. A change of output rate re-counts what is playing,
    /// which may take it over the budget; plays are then refused until it is under.</summary>
    public long BytesHeld => _bytesHeld;

    internal Mixer Mixer => _mixer;

    /// <summary>Tables counted against the budget now.</summary>
    internal int TablesCounted => _tables.Count;

    internal DecodeWorker Worker => _worker;

    internal OutputControl Control => _control;

    /// <summary>Starts an engine. Never throws for want of a device: without one, <see cref="Output"/> says so and
    /// voices wait (or run on silently, as <see cref="AudioEngineOptions.WhenSilent"/> says).</summary>
    /// <exception cref="ArgumentOutOfRangeException">An option is out of its range.</exception>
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

    /// <summary>Starts <paramref name="source"/> on a free voice, from the next <see cref="Update"/>. On an engine that
    /// failed, the voice is <see cref="VoiceState.Failed"/> at once, and holds no voice.</summary>
    public PlayResult Play(AudioSource source, PlayOptions? options = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        options ??= PlayOptions.Default;
        if (_failed != null)
        {
            return new PlayResult.Started(new Voice(_id, NoSlot, 0));
        }

        var slotIndex = FreeSlot();
        if (slotIndex < 0)
        {
            return new PlayResult.NoVoiceFree();
        }

        var slot = _slots[slotIndex];
        var rate = _accountedRate;
        var pair = (source.Rate.Hertz, rate);
        var sharedTable = pair.Item1 == pair.Item2 || _tables.ContainsKey(pair);
        var table = sharedTable ? 0 : ResampleTable.BytesFor(pair.Item1, pair.Item2);
        var own = OwnBytes(source, rate, RingSeconds, out var blocks);
        var left = _options.BudgetBytes - _bytesHeld;
        if (own + table > left || _bytesHeld + own + table > _options.BudgetBytes / 2)
        {
            // Past half the budget rings shrink to a quarter second each.
            own = OwnBytes(source, rate, TightRingSeconds, out blocks);
        }

        if (own + table > left || !RateFits(source.Rate.Hertz))
        {
            return new PlayResult.OverBudget(own + table, Math.Max(0, left));
        }

        slot.Play++;
        slot.Source = source;
        slot.Bytes = own;
        slot.Pair = pair;
        slot.Terminal = false;
        slot.Freed = false;
        slot.State = new VoiceState.Starting();
        _bytesHeld += own;
        HoldTable(pair, +1);

        var startAt = Math.Min(source.Rate.FrameAt(options.StartAt), source.Frames);
        slot.Setup = new VoiceSetup(slot.Play, source, new Ring(blocks), options.Loop, startAt, slot.Wanted.Seek);
        slot.Wanted.Play = slot.Play;
        slot.Wanted.Transport = Transport.Playing;
        slot.Wanted.Gain = options.Gain.Value;
        slot.Wanted.Pan = options.Pan.Value;
        slot.Dirty = true;
        return new PlayResult.Started(new Voice(_id, slotIndex, slot.Play));
    }

    public void Pause(Voice voice) => Change(voice, Transport.Paused);

    public void Resume(Voice voice) => Change(voice, Transport.Playing);

    /// <summary>Stops the voice, fading it out; it ends once the fade is heard. Final: nothing moves it after.</summary>
    public void Stop(Voice voice) => Change(voice, Transport.Stopped);

    public void SetGain(Voice voice, Gain gain)
    {
        var slot = Live(voice);
        if (slot != null)
        {
            slot.Wanted.Gain = gain.Value;
            slot.Dirty = true;
        }
    }

    public void SetPan(Voice voice, Pan pan)
    {
        var slot = Live(voice);
        if (slot != null)
        {
            slot.Wanted.Pan = pan.Value;
            slot.Dirty = true;
        }
    }

    /// <summary>Moves the voice to <paramref name="to"/> into its source, clamped to the source. Playing, it fades out,
    /// moves and fades in; paused, it stays paused there.</summary>
    public void Seek(Voice voice, TimeSpan to)
    {
        var slot = Live(voice);
        if (slot != null && slot.Wanted.Transport != Transport.Stopped)
        {
            slot.Wanted.Seek++;
            slot.Wanted.SeekTo = Math.Min(slot.Source!.Rate.FrameAt(to), slot.Source.Frames);
            slot.Dirty = true;
        }
    }

    /// <summary>What <paramref name="voice"/> is doing, as of the last <see cref="Update"/>.</summary>
    public VoiceState State(Voice voice)
    {
        if (voice.Engine == _id && voice.Slot == NoSlot && _failed != null)
        {
            return new VoiceState.Failed(_failed);
        }

        return Owned(voice)?.State ?? new VoiceState.Gone();
    }

    /// <summary>Sends what was asked since the last call, and takes in what the audio threads said: every voice's state,
    /// the output's, the counts, and which voices' slots are free again.</summary>
    public void Update()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_outputReports.TryTake())
        {
            Output = OutputState(_outputReports.Front);
            // The mixer's rate rides on every report, so a change is counted even if the output that brought it is
            // gone by now.
            var mixRate = _outputReports.Front.MixRate;
            if (mixRate != _accountedRate)
            {
                Recount(mixRate);
            }
        }

        if (_failed == null && Output is AudioOutputState.Failed)
        {
            Fail(StuckOutput);
        }

        Counters = new AudioCounters(Interlocked.Read(ref _counters.Starved), Interlocked.Read(ref _counters.Clamped));
        var sent = false;
        var inUse = 0;
        for (var i = 0; i < _slots.Length; i++)
        {
            var slot = _slots[i];
            if (slot.Play == 0 || slot.Freed)
            {
                continue;
            }

            inUse++;
            if (_failed != null)
            {
                continue;
            }

            var channel = _channels[i];
            if (slot.Dirty)
            {
                Send(slot, channel);
                sent = true;
            }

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
                    Free(slot, channel);
                    inUse--;
                }

                continue;
            }

            if (channel.Reports.TryTake() && channel.Reports.Front.Play == slot.Play)
            {
                slot.State = StateOf(channel.Reports.Front, slot.Source!);
            }
        }

        var wasInUse = _inUse;
        Volatile.Write(ref _inUse, inUse);
        if (sent)
        {
            _controlWake.Set();
        }

        if (inUse > 0 && wasInUse == 0)
        {
            _workerWake.Set();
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
        var controlJoined = _controlThread?.Join(TimeSpan.FromSeconds(3)) ?? true;
        var workerJoined = _workerThread?.Join(TimeSpan.FromSeconds(3)) ?? true;
        if (_controlThread == null)
        {
            _control.Shutdown();
        }

        // Only what no thread can still reach is let go: a worker that didn't stop keeps its decoders and rings, and a
        // mixer a render never left keeps everything it reaches.
        if (workerJoined)
        {
            _worker.ReleaseAll();
        }

        if (workerJoined && controlJoined && !_control.Failed)
        {
            _mixer.ReleaseAll();
            for (var i = 0; i < _slots.Length; i++)
            {
                _slots[i].Source = null;
                _slots[i].Setup = null;
                _channels[i].Setup = null;
            }

            _workerWake.Dispose();
            _controlWake.Dispose();
        }
    }

    private void RunWorker()
    {
        while (!_stopping)
        {
            // The mixer never signals (a signal can take a lock on the render thread): while any voice is in use the
            // worker looks for asks every few milliseconds, well within a ring's quarter second.
            if (!_worker.Step())
            {
                _workerWake.WaitOne(Volatile.Read(ref _inUse) > 0 ? 5 : Timeout.Infinite);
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

    private void Change(Voice voice, Transport transport)
    {
        var slot = Live(voice);
        if (slot != null && slot.Wanted.Transport != Transport.Stopped)
        {
            slot.Wanted.Transport = transport;
            slot.Dirty = true;
        }
    }

    private void Send(Slot slot, VoiceChannel channel)
    {
        slot.Dirty = false;
        if (slot.Setup != null)
        {
            // Written before the play's wanted state is published, which is how the mixer and worker come to read it.
            channel.Setup = slot.Setup;
            slot.Setup = null;
        }

        channel.Wants.Back = slot.Wanted;
        channel.Wants.Publish();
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

    /// <summary>The slot of a voice that can still be asked to change, or null.</summary>
    private Slot? Live(Voice voice)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var slot = Owned(voice);
        return slot == null || slot.Terminal ? null : slot;
    }

    /// <summary>Whether a voice of a source at <paramref name="hertz"/> keeps the rates playing to
    /// <see cref="MostRates"/>.</summary>
    private bool RateFits(int hertz)
    {
        Span<int> rates = stackalloc int[MostRates];
        var count = 0;
        foreach (var slot in _slots)
        {
            if (slot.Play == 0 || slot.Freed || slot.Source == null)
            {
                continue;
            }

            var rate = slot.Source.Rate.Hertz;
            if (rate == hertz)
            {
                return true;
            }

            if (!rates[..count].Contains(rate))
            {
                if (count == MostRates)
                {
                    return false;
                }

                rates[count++] = rate;
            }
        }

        return count < MostRates;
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

    /// <summary>Lets go of a play the mixer and worker both let go of: its budget, its table, and its source.</summary>
    private void Free(Slot slot, VoiceChannel channel)
    {
        slot.Freed = true;
        slot.FreedAt = ++_freed;
        _bytesHeld -= slot.Bytes;
        slot.Bytes = 0;
        HoldTable(slot.Pair, -1);
        slot.Source = null;
        slot.Setup = null;
        channel.Setup = null;
    }

    /// <summary>A render never left the gate, so the mixer and all it holds are kept as they are and touched by no one:
    /// every voice fails, and so will every play.</summary>
    private void Fail(string why)
    {
        _failed = why;
        foreach (var slot in _slots)
        {
            if (slot.Play != 0 && !slot.Freed && !slot.Terminal)
            {
                slot.Terminal = true;
                slot.State = new VoiceState.Failed(why);
            }
        }
    }

    /// <summary>Counts what each voice playing holds at <paramref name="rate"/>, the output's new rate.</summary>
    private void Recount(int rate)
    {
        _accountedRate = rate;
        foreach (var slot in _slots)
        {
            if (slot.Play == 0 || slot.Freed || slot.Source == null)
            {
                continue;
            }

            var from = slot.Source.Rate.Hertz;
            HoldTable(slot.Pair, -1);
            _bytesHeld -= Resampler.BytesFor(from, slot.Pair.To);
            slot.Bytes -= Resampler.BytesFor(from, slot.Pair.To);
            slot.Pair = (from, rate);
            HoldTable(slot.Pair, +1);
            _bytesHeld += Resampler.BytesFor(from, rate);
            slot.Bytes += Resampler.BytesFor(from, rate);
        }
    }

    /// <summary>Counts one more or one fewer voice using the table for <paramref name="pair"/>: its bytes are held while
    /// any voice uses it.</summary>
    private void HoldTable((int From, int To) pair, int by)
    {
        if (pair.From == pair.To)
        {
            return;
        }

        var count = _tables.GetValueOrDefault(pair) + by;
        if (count <= 0)
        {
            _tables.Remove(pair);
            _bytesHeld -= ResampleTable.BytesFor(pair.From, pair.To);
        }
        else
        {
            if (count == 1 && by > 0)
            {
                _bytesHeld += ResampleTable.BytesFor(pair.From, pair.To);
            }

            _tables[pair] = count;
        }
    }

    /// <summary>What one voice of <paramref name="source"/> holds of its own: its ring, its decoder and its
    /// resampler.</summary>
    private static long OwnBytes(AudioSource source, int rate, double seconds, out int blocks)
    {
        blocks = Math.Max(2, (int)Math.Ceiling(seconds * rate / Block.MostFrames));
        var ring = (long)blocks * Block.MostFrames * 2 * sizeof(float);
        return ring + source.DecoderBytes + Resampler.BytesFor(source.Rate.Hertz, rate);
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

        /// <summary>A play's setup, until <see cref="Update"/> sends it.</summary>
        public VoiceSetup? Setup;

        public bool Dirty;
        public AudioSource? Source;
        public VoiceState State = new VoiceState.Gone();

        /// <summary>What the play holds of its own (its table aside).</summary>
        public long Bytes;

        public (int From, int To) Pair;
        public bool Terminal;
        public bool Freed;
        public long FreedAt;
    }
}
