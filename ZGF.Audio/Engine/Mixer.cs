using ZGF.Audio.Signal;

namespace ZGF.Audio.Engine;

/// <summary>What a voice is doing in the mixer. Every voice is in exactly one; what it reports, whether it needs an
/// output and when it ends are each read off it in one place.</summary>
internal enum Phase
{
    /// <summary>The slot holds no play.</summary>
    Idle,

    /// <summary>Its epoch is asked for and nothing of it mixed: it starts sounding at its first block if it is wanted
    /// playing, and holds there if not.</summary>
    Waiting,

    /// <summary>Mixing, the envelope at or gliding to full.</summary>
    Sounding,

    /// <summary>Gliding to silence, then doing <see cref="MixVoice.Then"/>.</summary>
    Fading,

    /// <summary>Paused, silent, its place in the ring kept.</summary>
    Holding,

    /// <summary>Nothing more will be mixed (its source ended, or it was stopped); it ends once what was mixed is
    /// heard.</summary>
    Finished,

    /// <summary>Ended or failed, and let go of.</summary>
    Done,
}

/// <summary>What a fade to silence leads to.</summary>
internal enum FadeThen
{
    Pause,
    Seek,
    Stop,
}

/// <summary>The render core and its voices. It belongs to one thread at a time: the output rendering through its gate,
/// or the control thread while no output renders (which calls <see cref="Render"/> with no frames: what is wanted
/// still applies, and fades complete at once). <see cref="Render"/> never allocates, locks, logs or waits: the worker
/// learns of new asks from the slots' dirty bits, which it polls.</summary>
internal sealed class Mixer
{
    public const int DefaultRate = 48_000;

    private readonly VoiceChannel[] _channels;
    private readonly MixVoice[] _voices;
    private readonly MixerCounters _counters;
    private long _dirty;
    private float[] _shape = Ramp.Shape(DefaultRate / 200);
    private long _rendered;
    private long _attachedAt;
    private long _lastHeard = -1;
    private int _active;

    public Mixer(VoiceChannel[] channels, MixerCounters counters)
    {
        _channels = channels;
        _counters = counters;
        _voices = new MixVoice[channels.Length];
        for (var i = 0; i < _voices.Length; i++)
        {
            _voices[i] = new MixVoice(HistoryFor(DefaultRate));
        }
    }

    /// <summary>The rate it mixes at: the output's, or 48 kHz before any.</summary>
    public int Rate { get; private set; } = DefaultRate;

    /// <summary>Moves on whenever <see cref="Rate"/> does; blocks of another generation are never played.</summary>
    public int Generation { get; private set; } = 1;

    /// <summary>How many voices need an output (<see cref="NeedsOutput"/>); any thread may read it.</summary>
    public int Active => Volatile.Read(ref _active);

    /// <summary>The worker's mailbox bits: which slots' asks are new.</summary>
    public long TakeDirty() => Interlocked.Exchange(ref _dirty, 0);

    /// <summary>Called as each render starts; a test's way to hold a render inside the gate.</summary>
    internal Action? DuringRender { get; set; }

    /// <summary>Gives the mixer to an output of <paramref name="rate"/> Hz. Control thread, every gate closed. What the
    /// last output mixed and no one heard is lost with it, so each voice goes on from what it should play next: a seek
    /// under way from its target, a voice heard from where it was heard; a stop, or an end all heard, ends.</summary>
    public void Attach(int rate)
    {
        var newRate = rate != Rate;
        if (newRate)
        {
            var old = _shape;
            Rate = rate;
            Generation++;
            _shape = Ramp.Shape(Math.Max(1, rate / 200));
            foreach (var voice in _voices)
            {
                voice.Gain.Rescale(old, _shape);
                voice.Left.Rescale(old, _shape);
                voice.Right.Rescale(old, _shape);
            }
        }

        var history = HistoryFor(rate);
        for (var slot = 0; slot < _voices.Length; slot++)
        {
            var voice = _voices[slot];
            if (voice.Phase is Phase.Idle or Phase.Done)
            {
                voice.Resize(history);
                continue;
            }

            // Where it was heard is read from the old timeline, before it makes way for one sized for the new rate.
            var heard = HeardFrame(voice);
            var tailHeard = TailHeard(voice);
            voice.Resize(history);
            voice.LastOut = -1;
            switch (voice.Phase)
            {
                case Phase.Waiting:
                    if (newRate)
                    {
                        BeginEpoch(slot, voice, voice.Kind, voice.Target);
                    }

                    break;
                case Phase.Fading when voice.Then == FadeThen.Stop:
                    Finish(slot, voice, Terminal.Ended, null);
                    break;
                case Phase.Fading when voice.Then == FadeThen.Seek:
                    BeginEpoch(slot, voice, EpochKind.Seek, voice.ThenTarget);
                    break;
                case Phase.Finished when voice.Stopped || tailHeard:
                    Finish(slot, voice, Terminal.Ended, null);
                    break;
                case Phase.Sounding:
                case Phase.Fading:
                case Phase.Holding:
                case Phase.Finished:
                    if (heard < 0)
                    {
                        BeginEpoch(slot, voice, voice.Kind, voice.Target);
                    }
                    else
                    {
                        BeginEpoch(slot, voice, EpochKind.Resume, heard);
                    }

                    break;
                default:
                    throw new InvalidOperationException($"Unknown phase {voice.Phase}.");
            }
        }

        _attachedAt = _rendered;
        _lastHeard = -1;
    }

    /// <summary>Renders <c>stereo.Length / 2</c> frames, adding every voice's into <paramref name="stereo"/> (which it
    /// clears first), after applying what the engine's thread wants. <paramref name="heard"/> is the output frame heard
    /// now, counted from when this output was attached, or −1 if it can't say yet.</summary>
    public void Render(Span<float> stereo, long heard)
    {
        DuringRender?.Invoke();
        stereo.Clear();
        var frames = stereo.Length / 2;
        var active = 0;
        if (heard >= 0)
        {
            _lastHeard = _attachedAt + heard;
        }

        for (var slot = 0; slot < _voices.Length; slot++)
        {
            var channel = _channels[slot];
            var voice = _voices[slot];
            if (channel.Wants.TryTake())
            {
                Apply(slot, voice, channel);
            }

            if (voice.Phase is Phase.Idle or Phase.Done)
            {
                continue;
            }

            if (frames > 0)
            {
                Mix(slot, voice, stereo, frames);
            }
            else
            {
                Settle(slot, voice);
            }

            // The one place a voice ends: finished, and all it mixed heard.
            if (voice.Phase == Phase.Finished && TailHeard(voice))
            {
                Finish(slot, voice, Terminal.Ended, null);
            }

            if (voice.Phase is Phase.Idle or Phase.Done)
            {
                continue;
            }

            Publish(voice, channel);
            if (NeedsOutput(voice))
            {
                active++;
            }
        }

        Clamp(stereo);
        _rendered += frames;
        Volatile.Write(ref _active, active);
        Interlocked.Increment(ref _counters.Renders);
    }

    /// <summary>Applies the newest wanted state: a new play; then a stop, which is final; else a seek and then the
    /// transport; then gain and pan.</summary>
    private void Apply(int slot, MixVoice voice, VoiceChannel channel)
    {
        ref readonly var wanted = ref channel.Wants.Front;
        if (wanted.Play != voice.Play)
        {
            var setup = channel.Setup;
            if (wanted.Play == 0 || setup == null || setup.Play != wanted.Play)
            {
                return;
            }

            voice.Start(setup, wanted);
            BeginEpoch(slot, voice, EpochKind.Start, Math.Clamp(setup.StartAt, 0, setup.Source.Frames));
        }

        if (voice.Phase is Phase.Idle or Phase.Done)
        {
            return;
        }

        if (wanted.Transport == Transport.Stopped)
        {
            Stop(voice);
        }
        else if (!voice.Stopped)
        {
            if (wanted.Seek != voice.SeekApplied)
            {
                voice.SeekApplied = wanted.Seek;
                SeekTo(slot, voice, Math.Clamp(wanted.SeekTo, 0, voice.Setup!.Source.Frames));
            }

            voice.WantPlay = wanted.Transport == Transport.Playing;
            if (voice.WantPlay)
            {
                Resume(voice);
            }
            else
            {
                Pause(voice);
            }
        }

        voice.Gain.GlideTo(wanted.Gain, _shape);
        voice.Left.GlideTo(wanted.Pan > 0 ? 1f - wanted.Pan : 1f, _shape);
        voice.Right.GlideTo(wanted.Pan < 0 ? 1f + wanted.Pan : 1f, _shape);
    }

    private void Stop(MixVoice voice)
    {
        voice.WantPlay = false;
        voice.Stopped = true;
        switch (voice.Phase)
        {
            case Phase.Sounding:
                FadeOut(voice, FadeThen.Stop, 0);
                break;
            case Phase.Fading:
                voice.Then = FadeThen.Stop;
                break;
            case Phase.Waiting:
            case Phase.Holding:
            case Phase.Finished:
                voice.Phase = Phase.Finished;
                break;
            default:
                throw new InvalidOperationException($"Can't stop a voice that is {voice.Phase}.");
        }
    }

    private void SeekTo(int slot, MixVoice voice, long target)
    {
        switch (voice.Phase)
        {
            case Phase.Sounding:
                FadeOut(voice, FadeThen.Seek, target);
                break;
            case Phase.Fading:
                voice.Then = FadeThen.Seek;
                voice.ThenTarget = target;
                break;
            case Phase.Waiting:
            case Phase.Holding:
            case Phase.Finished:
                BeginEpoch(slot, voice, EpochKind.Seek, target);
                break;
            default:
                throw new InvalidOperationException($"Can't seek a voice that is {voice.Phase}.");
        }
    }

    private void Pause(MixVoice voice)
    {
        if (voice.Phase == Phase.Sounding)
        {
            FadeOut(voice, FadeThen.Pause, 0);
        }
    }

    private void Resume(MixVoice voice)
    {
        if (voice.Phase == Phase.Holding || (voice.Phase == Phase.Fading && voice.Then == FadeThen.Pause))
        {
            voice.Phase = Phase.Sounding;
            voice.Envelope.GlideTo(1f, _shape);
        }
    }

    private void FadeOut(MixVoice voice, FadeThen then, long target)
    {
        voice.Phase = Phase.Fading;
        voice.Then = then;
        voice.ThenTarget = target;
        voice.Envelope.GlideTo(0f, _shape);
    }

    /// <summary>The fade reached silence, or had nothing left to fade: now do what it was for.</summary>
    private void CompleteFade(int slot, MixVoice voice)
    {
        voice.Envelope.Set(0f);
        switch (voice.Then)
        {
            case FadeThen.Pause:
                voice.Phase = Phase.Holding;
                break;
            case FadeThen.Seek:
                BeginEpoch(slot, voice, EpochKind.Seek, voice.ThenTarget);
                break;
            case FadeThen.Stop:
                voice.Phase = Phase.Finished;
                break;
            default:
                throw new InvalidOperationException($"Unknown fade {voice.Then}.");
        }
    }

    /// <summary>With no output there is nothing to ramp over or to hear: a fade completes now; a voice whose next block
    /// is its end finishes, if it is waiting or held, or sounding with all it mixed heard (one with some unheard plays
    /// it again from where it was heard when an output comes); and a stop ends.</summary>
    private void Settle(int slot, MixVoice voice)
    {
        // Every phase has its arm, as in Mix: a fade completes first, then the phase it led to is settled in turn.
        while (true)
        {
            switch (voice.Phase)
            {
                case Phase.Fading:
                    CompleteFade(slot, voice);
                    continue;
                case Phase.Waiting:
                case Phase.Holding:
                    FinishIfAtEnd(slot, voice);
                    if (voice.Phase == Phase.Finished)
                    {
                        continue;
                    }

                    return;
                case Phase.Sounding:
                    if (TailHeard(voice))
                    {
                        FinishIfAtEnd(slot, voice);
                        if (voice.Phase == Phase.Finished)
                        {
                            continue;
                        }
                    }

                    return;
                case Phase.Finished:
                    if (voice.Stopped)
                    {
                        Finish(slot, voice, Terminal.Ended, null);
                    }

                    return;
                case Phase.Idle:
                case Phase.Done:
                    return;
                default:
                    throw new InvalidOperationException($"Unknown phase {voice.Phase}.");
            }
        }
    }

    private void Mix(int slot, MixVoice voice, Span<float> stereo, int frames)
    {
        var i = 0;
        while (i < frames)
        {
            switch (voice.Phase)
            {
                case Phase.Waiting:
                    if (FinishIfAtEnd(slot, voice) == null || !voice.WantPlay)
                    {
                        return;
                    }

                    voice.Phase = Phase.Sounding;
                    voice.FirstOut = _rendered + i;
                    voice.Envelope.GlideTo(1f, _shape);
                    break;
                case Phase.Holding:
                    FinishIfAtEnd(slot, voice);
                    return;
                case Phase.Finished:
                case Phase.Done:
                    return;
                case Phase.Sounding:
                case Phase.Fading:
                    var block = Current(voice);
                    if (block == null)
                    {
                        if (voice.Phase == Phase.Fading)
                        {
                            CompleteFade(slot, voice);
                            break;
                        }

                        Interlocked.Add(ref _counters.Starved, frames - i);
                        return;
                    }

                    if (block.Kind == BlockKind.Failed)
                    {
                        Finish(slot, voice, Terminal.Failed, block.Why);
                        return;
                    }

                    if (block.Kind == BlockKind.End)
                    {
                        // The source ran out: a seek under way goes on from its target; anything else is finished.
                        if (voice.Phase == Phase.Fading && voice.Then == FadeThen.Seek)
                        {
                            CompleteFade(slot, voice);
                            break;
                        }

                        if (AtEnd(slot, voice))
                        {
                            break;
                        }

                        return;
                    }

                    i += MixRun(voice, block, stereo, i, frames);
                    if (voice.Phase == Phase.Fading && voice.Silent)
                    {
                        CompleteFade(slot, voice);
                    }

                    break;
                default:
                    throw new InvalidOperationException($"Unknown phase {voice.Phase}.");
            }
        }
    }

    /// <summary>Mixes as many frames of <paramref name="block"/> as fit from frame <paramref name="i"/>, stopping where
    /// a fade reaches silence; how many it mixed.</summary>
    private int MixRun(MixVoice voice, Block block, Span<float> stereo, int i, int frames)
    {
        var shape = _shape;
        var run = Math.Min(block.Valid - voice.Offset, frames - i);
        var startOut = _rendered + i;
        var startPosition = block.Position + voice.Offset * block.Step;
        var samples = block.Samples;
        var fading = voice.Phase == Phase.Fading;
        var taken = 0;
        while (taken < run && !(fading && voice.Silent))
        {
            var g = voice.Gain.Value(shape) * voice.Envelope.Value(shape);
            var at = (voice.Offset + taken) * 2;
            var o = (i + taken) * 2;
            stereo[o] += samples[at] * g * voice.Left.Value(shape);
            stereo[o + 1] += samples[at + 1] * g * voice.Right.Value(shape);
            voice.Envelope.Advance();
            voice.Gain.Advance();
            voice.Left.Advance();
            voice.Right.Advance();
            taken++;
        }

        if (taken > 0)
        {
            voice.LastOut = startOut + taken;
            if (voice.History.Add(startOut, taken, startPosition, block.Step, block.Den))
            {
                Interlocked.Increment(ref _counters.HistoryDropped);
            }
        }

        voice.Offset += taken;
        if (voice.Offset >= block.Valid)
        {
            voice.Setup!.Ring.Read();
            voice.Offset = 0;
        }

        return taken;
    }

    /// <summary>The voice's next block if it holds audio; if it is the source's end the voice is finished (or starts
    /// again, <see cref="AtEnd"/>), if it failed the voice fails, and either way (as for an empty ring) null.</summary>
    private Block? FinishIfAtEnd(int slot, MixVoice voice)
    {
        var block = Current(voice);
        switch (block?.Kind)
        {
            case null:
            case BlockKind.Audio:
                return block;
            case BlockKind.End:
                AtEnd(slot, voice);
                return null;
            case BlockKind.Failed:
                Finish(slot, voice, Terminal.Failed, block.Why);
                return null;
            default:
                throw new InvalidOperationException($"Unknown block {block.Kind}.");
        }
    }

    /// <summary>The source's end is the voice's next block: it is finished, unless it was asked to loop after the worker
    /// made its end, when it starts again from the source's start, silent until its first block. Whether it did.</summary>
    private bool AtEnd(int slot, MixVoice voice)
    {
        voice.Envelope.Set(0f);
        if (voice.Setup!.Loop && voice.Setup.Source.Frames > 0)
        {
            BeginEpoch(slot, voice, EpochKind.Resume, 0);
            return true;
        }

        voice.Phase = Phase.Finished;
        return false;
    }

    /// <summary>The block to play from, dropping any of an older epoch or another generation.</summary>
    private Block? Current(MixVoice voice)
    {
        var ring = voice.Setup!.Ring;
        while (true)
        {
            var block = ring.Readable();
            if (block == null)
            {
                return null;
            }

            if (block.Epoch == voice.Epoch && block.Generation == Generation)
            {
                return block;
            }

            ring.Read();
            voice.Offset = 0;
        }
    }

    /// <summary>Starts the voice afresh at <paramref name="target"/>: waiting, silent, until its first block.</summary>
    private void BeginEpoch(int slot, MixVoice voice, EpochKind kind, long target)
    {
        voice.Epoch++;
        voice.Phase = Phase.Waiting;
        voice.Kind = kind;
        voice.Target = target;
        voice.FirstOut = -1;
        voice.Offset = 0;
        voice.History.Clear();
        voice.Envelope.Set(0f);
        AskWorker(slot, voice, release: false);
    }

    /// <summary>Marks the play ended or failed, asks the worker to let it go and lets go of it here.</summary>
    private void Finish(int slot, MixVoice voice, int terminal, string? why)
    {
        voice.Phase = Phase.Done;
        voice.FirstOut = -1;
        voice.History.Clear();
        var channel = _channels[slot];
        channel.Why = why;
        Interlocked.Exchange(ref channel.TerminalWord, VoiceChannel.TerminalOf(voice.Play, terminal));
        AskWorker(slot, voice, release: true);
        voice.Setup = null;
        Volatile.Write(ref channel.MixerDone, voice.Play);
    }

    private void AskWorker(int slot, MixVoice voice, bool release)
    {
        var channel = _channels[slot];
        ref var ask = ref channel.Asks.Back;
        ask.Play = voice.Play;
        ask.Epoch = voice.Epoch;
        ask.Generation = Generation;
        ask.Rate = Rate;
        ask.From = voice.Target;
        ask.Release = release;
        channel.Asks.Publish();
        Interlocked.Or(ref _dirty, 1L << slot);
    }

    /// <summary>Whether all it mixed on this output has been heard (or it mixed nothing).</summary>
    private bool TailHeard(MixVoice voice) => voice.LastOut < 0 || (_lastHeard >= 0 && _lastHeard >= voice.LastOut);

    /// <summary>Whether it needs an output: to start, to sound, to fade, or for what it mixed to be heard. A voice
    /// paused, or waiting paused, doesn't.</summary>
    private bool NeedsOutput(MixVoice voice)
    {
        var byPhase = voice.Phase switch
        {
            Phase.Waiting => voice.WantPlay,
            Phase.Sounding or Phase.Fading or Phase.Finished => true,
            Phase.Holding or Phase.Idle or Phase.Done => false,
            _ => throw new InvalidOperationException($"Unknown phase {voice.Phase}."),
        };
        return byPhase || !TailHeard(voice);
    }

    /// <summary>The source frame heard now, if anything of the voice's epoch was; else −1.</summary>
    private long HeardFrame(MixVoice voice)
    {
        return voice.FirstOut >= 0 && _lastHeard >= voice.FirstOut ? voice.FrameAt(_lastHeard) : -1;
    }

    /// <summary>Says what the voice is doing, read off its phase.</summary>
    private void Publish(MixVoice voice, VoiceChannel channel)
    {
        var heard = HeardFrame(voice);
        var (state, frame) = voice.Phase switch
        {
            Phase.Waiting => Unheard(voice),
            Phase.Sounding => heard >= 0 ? (Heard.Playing, heard) : Unheard(voice),
            // Finished while paused (the pause's fade ran into the end) still says paused until it ends.
            Phase.Finished when !voice.WantPlay && !voice.Stopped => (Heard.Paused, heard >= 0 ? heard : voice.Target),
            Phase.Finished => heard >= 0 ? (Heard.Playing, heard) : Unheard(voice),
            Phase.Fading => voice.Then switch
            {
                FadeThen.Seek => (Heard.Seeking, voice.ThenTarget),
                FadeThen.Pause => (Heard.Paused, heard >= 0 ? heard : voice.Target),
                FadeThen.Stop => heard >= 0 ? (Heard.Playing, heard) : Unheard(voice),
                _ => throw new InvalidOperationException($"Unknown fade {voice.Then}."),
            },
            Phase.Holding => (Heard.Paused, heard >= 0 ? heard : voice.Target),
            _ => throw new InvalidOperationException($"Can't report a voice that is {voice.Phase}."),
        };

        ref var report = ref channel.Reports.Back;
        report.Play = voice.Play;
        report.Heard = state;
        report.Frame = frame;
        channel.Reports.Publish();
    }

    /// <summary>What a voice nothing of whose epoch has been heard is doing: by how the epoch began, and whether it is
    /// wanted playing. A paused seek is done once its first block is ready.</summary>
    private (Heard, long) Unheard(MixVoice voice)
    {
        var state = voice.Kind switch
        {
            EpochKind.Start => voice.WantPlay ? Heard.Starting : Heard.Paused,
            EpochKind.Seek => voice.WantPlay || Current(voice) == null ? Heard.Seeking : Heard.Paused,
            EpochKind.Resume => voice.WantPlay ? Heard.Playing : Heard.Paused,
            _ => throw new InvalidOperationException($"Unknown epoch {voice.Kind}."),
        };
        return (state, voice.Target);
    }

    /// <summary>Clamps the mix to ±1, and a NaN (which no source should make) to 0, counting each.</summary>
    private void Clamp(Span<float> stereo)
    {
        var clamped = 0;
        for (var i = 0; i < stereo.Length; i++)
        {
            var s = stereo[i];
            if (s > 1f)
            {
                stereo[i] = 1f;
                clamped++;
            }
            else if (s < -1f)
            {
                stereo[i] = -1f;
                clamped++;
            }
            else if (float.IsNaN(s))
            {
                stereo[i] = 0f;
                clamped++;
            }
        }

        if (clamped > 0)
        {
            Interlocked.Add(ref _counters.Clamped, clamped);
        }
    }

    /// <summary>Lets go of every voice's setup, as the engine is disposed and no thread renders.</summary>
    public void ReleaseAll()
    {
        foreach (var voice in _voices)
        {
            voice.Setup = null;
            voice.Phase = Phase.Done;
        }
    }

    /// <summary>Segments to cover 2 s at <paramref name="rate"/> with every one a separate block, and 32 more.</summary>
    private static int HistoryFor(int rate) => 2 * rate / Block.MostFrames + 32;
}

internal enum EpochKind
{
    /// <summary>From the play's start.</summary>
    Start,

    /// <summary>From a seek asked.</summary>
    Seek,

    /// <summary>From where it was heard, after a hand-over.</summary>
    Resume,
}

/// <summary>One voice as the mixer holds it: its <see cref="Phase"/>, its epoch, and what it mixed on this
/// output.</summary>
internal sealed class MixVoice(int history)
{
    public int Play;
    public VoiceSetup? Setup;
    public Phase Phase;

    /// <summary>What a <see cref="Phase.Fading"/> voice does at silence, and a seek's target.</summary>
    public FadeThen Then;

    public long ThenTarget;

    /// <summary>Whether the engine wants it playing (not paused, not stopped).</summary>
    public bool WantPlay;

    /// <summary>Whether it was stopped, which is final: nothing moves it after, and detached it ends at once.</summary>
    public bool Stopped;

    public int SeekApplied;
    public int Epoch;
    public EpochKind Kind;

    /// <summary>Where the current epoch starts, in source frames.</summary>
    public long Target;

    /// <summary>The output frame the epoch's first frame was mixed at, −1 before.</summary>
    public long FirstOut = -1;

    /// <summary>The output frame after the last it was mixed into on this output, of any epoch; −1 if none.</summary>
    public long LastOut = -1;

    /// <summary>Frames of the ring's front block already mixed.</summary>
    public int Offset;

    public Ramp Envelope;
    public Ramp Gain;
    public Ramp Left;
    public Ramp Right;
    public Timeline History = new(history);

    /// <summary>Whether its envelope is at silence and staying there.</summary>
    public bool Silent => !Envelope.Moving && Envelope.Target == 0f;

    public void Start(VoiceSetup setup, in Wanted wanted)
    {
        Play = setup.Play;
        Setup = setup;
        WantPlay = wanted.Transport == Transport.Playing;
        Stopped = false;
        SeekApplied = setup.SeekBase;
        Epoch = 0;
        LastOut = -1;
        Gain = new Ramp(wanted.Gain);
        Left = new Ramp(wanted.Pan > 0 ? 1f - wanted.Pan : 1f);
        Right = new Ramp(wanted.Pan < 0 ? 1f + wanted.Pan : 1f);
    }

    public void Resize(int history)
    {
        if (History.Capacity != history)
        {
            History = new Timeline(history);
        }
    }

    /// <summary>The source frame heard at output frame <paramref name="outFrame"/>: where in the source, its loop
    /// applied; −1 if nothing of the epoch was heard by then.</summary>
    public long FrameAt(long outFrame)
    {
        var ticks = History.PositionAt(outFrame, out var den);
        if (ticks < 0)
        {
            return -1;
        }

        var source = Setup!.Source;
        var frame = ticks / den;
        // Only a loop takes it past the end (and it may since have been asked not to loop): where it is in its pass.
        if (frame > source.Frames && source.Frames > 0)
        {
            return frame % source.Frames;
        }

        return frame;
    }
}
