using ZGF.Audio.Signal;

namespace ZGF.Audio.Engine;

/// <summary>The render core and its voices. It belongs to one thread at a time: the output rendering through its gate,
/// or the control thread while no output renders (which calls <see cref="Render"/> with no frames, so what is wanted is
/// still applied). <see cref="Render"/> never allocates, locks, logs or waits: the worker learns of new asks from the
/// slots' dirty bits, which it polls.</summary>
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

    /// <summary>How many voices need an output: playing, fading, or with anything mixed still to be heard (a pause
    /// whose fade was heard doesn't); any thread may read it.</summary>
    public int Active => Volatile.Read(ref _active);

    /// <summary>The worker's mailbox bits: which slots' asks are new.</summary>
    public long TakeDirty() => Interlocked.Exchange(ref _dirty, 0);

    /// <summary>Called as each render starts; a test's way to hold a render inside the gate.</summary>
    internal Action? DuringRender { get; set; }

    /// <summary>Gives the mixer to an output of <paramref name="rate"/> Hz. Control thread, every gate closed. A new rate
    /// moves the generation on. A voice stopping ends, as nothing of it is left to hear; every other voice that was
    /// rendered re-seeks to what it should play next, so what the last output rendered and no one heard is played
    /// again.</summary>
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
                voice.Envelope.Rescale(old, _shape);
                voice.Gain.Rescale(old, _shape);
                voice.Left.Rescale(old, _shape);
                voice.Right.Rescale(old, _shape);
            }
        }

        var history = HistoryFor(rate);
        for (var slot = 0; slot < _voices.Length; slot++)
        {
            var voice = _voices[slot];
            if (voice.Play == 0 || voice.Done)
            {
                voice.Resize(history);
                continue;
            }

            if (voice.Stopping)
            {
                Finish(slot, voice, Terminal.Ended, null);
                continue;
            }

            // Where it was heard is read from the old timeline, before it makes way for one sized for the new rate.
            var moves = newRate || voice.FirstOut >= 0 || voice.SeekQueued || voice.Draining;
            var (kind, target) = moves ? NextAfterHandOver(voice) : (voice.Kind, voice.Target);
            voice.Resize(history);
            voice.LastOut = -1;
            if (moves)
            {
                BeginEpoch(slot, voice, kind, target);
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

            if (voice.Play == 0 || voice.Done)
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

            if (!voice.Done)
            {
                Publish(slot, voice, channel);
            }

            if (!voice.Done && (voice.NeedsOutput || voice.LastOut > _lastHeard))
            {
                active++;
            }
        }

        Clamp(stereo);
        _rendered += frames;
        Volatile.Write(ref _active, active);
        Interlocked.Increment(ref _counters.Renders);
    }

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

        if (voice.Play == 0 || voice.Done)
        {
            return;
        }

        // Stop is final: nothing after it moves the voice.
        if (!voice.Stopping && wanted.Seek != voice.SeekApplied)
        {
            voice.SeekApplied = wanted.Seek;
            var target = Math.Clamp(wanted.SeekTo, 0, voice.Setup!.Source.Frames);
            if (voice.Audible)
            {
                voice.SeekQueued = true;
                voice.QueuedTarget = target;
                voice.Envelope.GlideTo(0f, _shape);
            }
            else
            {
                voice.SeekQueued = false;
                BeginEpoch(slot, voice, EpochKind.Seek, target);
            }
        }

        switch (wanted.Transport)
        {
            case Transport.Stopped:
                if (!voice.Stopping)
                {
                    voice.Stopping = true;
                    voice.WantPlay = false;
                    voice.SeekQueued = false;
                    if (voice.Audible)
                    {
                        voice.Envelope.GlideTo(0f, _shape);
                    }
                    else
                    {
                        voice.Draining = true;
                    }
                }

                break;
            case Transport.Paused:
                if (voice.WantPlay)
                {
                    voice.WantPlay = false;
                    voice.Envelope.GlideTo(0f, _shape);
                }

                break;
            case Transport.Playing:
                if (!voice.WantPlay && !voice.Stopping)
                {
                    voice.WantPlay = true;
                    if (voice.FirstOut >= 0 && !voice.SeekQueued && !voice.Draining)
                    {
                        voice.Envelope.GlideTo(1f, _shape);
                    }
                }

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(wanted.Transport), wanted.Transport, null);
        }

        voice.Gain.GlideTo(wanted.Gain, _shape);
        voice.Left.GlideTo(wanted.Pan > 0 ? 1f - wanted.Pan : 1f, _shape);
        voice.Right.GlideTo(wanted.Pan < 0 ? 1f + wanted.Pan : 1f, _shape);
    }

    /// <summary>With no output rendering there is nothing to ramp over or to wait to be heard: what would glide to
    /// silence is silent now, a stop ends, and an epoch that ends or fails before anything of it was rendered does so
    /// now.</summary>
    private void Settle(int slot, MixVoice voice)
    {
        if (voice.Stopping)
        {
            Finish(slot, voice, Terminal.Ended, null);
            return;
        }

        if (voice.SeekQueued)
        {
            voice.SeekQueued = false;
            BeginEpoch(slot, voice, EpochKind.Seek, voice.QueuedTarget);
        }

        if (voice.Envelope.Target == 0f)
        {
            voice.Envelope.Set(0f);
        }

        // Detached, an epoch that was rendered and not all heard plays again from where it was heard when an output comes;
        // one nothing of which was rendered, or all of which was heard, ends here if nothing of it is left.
        var allHeard = voice.LastOut >= 0 && voice.LastOut <= _lastHeard;
        if (EndIfNothingToPlay(slot, voice, evenIfRendered: allHeard))
        {
            Finish(slot, voice, Terminal.Ended, null);
        }
    }

    /// <summary>A voice whose next block is its end (an empty sound, a seek to the end, a pause just as it ran out)
    /// drains, playing or not; one whose next block failed fails. Whether it began draining.</summary>
    private bool EndIfNothingToPlay(int slot, MixVoice voice, bool evenIfRendered)
    {
        if ((voice.FirstOut >= 0 && !evenIfRendered) || voice.Draining)
        {
            return false;
        }

        var block = Current(voice, voice.Setup!.Ring);
        if (block?.Kind == BlockKind.End)
        {
            voice.Draining = true;
            return true;
        }

        if (block?.Kind == BlockKind.Failed)
        {
            Finish(slot, voice, Terminal.Failed, block.Why);
        }

        return false;
    }

    /// <summary>Lets go of every voice's setup, as the engine is disposed and no thread renders.</summary>
    public void ReleaseAll()
    {
        foreach (var voice in _voices)
        {
            voice.Setup = null;
            voice.Done = true;
        }
    }

    private void Mix(int slot, MixVoice voice, Span<float> stereo, int frames)
    {
        if (voice.Draining)
        {
            return;
        }

        var ring = voice.Setup!.Ring;
        var shape = _shape;
        for (var i = 0; i < frames; i++)
        {
            if (voice.Silent)
            {
                if (voice.Stopping)
                {
                    voice.Draining = true;
                    return;
                }

                if (voice.SeekQueued)
                {
                    voice.SeekQueued = false;
                    BeginEpoch(slot, voice, EpochKind.Seek, voice.QueuedTarget);
                }

                if (!voice.WantPlay)
                {
                    // Paused just as the sound ran out: nothing is left to resume, so it ends once heard.
                    EndIfNothingToPlay(slot, voice, evenIfRendered: true);
                    return;
                }
            }

            var block = Current(voice, ring);
            if (block == null)
            {
                if (voice.Envelope.Target == 0f)
                {
                    voice.Envelope.Set(0f);
                }
                else if (voice.FirstOut >= 0)
                {
                    Interlocked.Add(ref _counters.Starved, frames - i);
                }

                return;
            }

            if (block.Kind == BlockKind.End)
            {
                // Nothing is left to fade: the source ended, so it is silent from here.
                voice.Envelope.Set(0f);
                if (voice.SeekQueued && !voice.Stopping)
                {
                    voice.SeekQueued = false;
                    BeginEpoch(slot, voice, EpochKind.Seek, voice.QueuedTarget);
                    i--;
                    continue;
                }

                voice.Draining = true;
                return;
            }

            if (block.Kind == BlockKind.Failed)
            {
                Finish(slot, voice, Terminal.Failed, block.Why);
                return;
            }

            if (voice.FirstOut < 0)
            {
                voice.FirstOut = _rendered + i;
                if (voice.WantPlay)
                {
                    voice.Envelope.GlideTo(1f, shape);
                }
            }

            // As many frames of this block as fit, frame by frame for the ramps.
            var run = Math.Min(block.Valid - voice.Offset, frames - i);
            var startOut = _rendered + i;
            var startPosition = block.Position + voice.Offset * block.Step;
            var samples = block.Samples;
            var taken = 0;
            while (taken < run)
            {
                if (voice.Silent && (voice.SeekQueued || voice.Stopping || !voice.WantPlay))
                {
                    break;
                }

                var e = voice.Envelope.Value(shape);
                var g = voice.Gain.Value(shape) * e;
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
            i += taken - 1;
            if (voice.Offset >= block.Valid)
            {
                ring.Read();
                voice.Offset = 0;
            }
        }
    }

    /// <summary>The block to play from, dropping any of an older epoch or another generation.</summary>
    private Block? Current(MixVoice voice, Ring ring)
    {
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

    /// <summary>Starts the voice afresh at <paramref name="target"/>: silent until its first block, then fading in.</summary>
    private void BeginEpoch(int slot, MixVoice voice, EpochKind kind, long target)
    {
        voice.Epoch++;
        voice.Kind = kind;
        voice.Target = target;
        voice.FirstOut = -1;
        voice.Draining = false;
        voice.Offset = 0;
        voice.History.Clear();
        voice.Envelope.Set(0f);
        AskWorker(slot, voice, release: false);
    }

    private (EpochKind Kind, long Target) NextAfterHandOver(MixVoice voice)
    {
        if (voice.SeekQueued)
        {
            voice.SeekQueued = false;
            return (EpochKind.Seek, voice.QueuedTarget);
        }

        var heard = voice.FirstOut >= 0 && _lastHeard >= voice.FirstOut ? voice.FrameAt(_lastHeard) : -1;
        return heard < 0 ? (voice.Kind, voice.Target) : (EpochKind.Resume, heard);
    }

    /// <summary>Marks the play ended or failed, asks the worker to let it go and lets go of it here.</summary>
    private void Finish(int slot, MixVoice voice, int terminal, string? why)
    {
        voice.Done = true;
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

    private void Publish(int slot, MixVoice voice, VoiceChannel channel)
    {
        var heard = _lastHeard;

        // Ended when the last of it is heard, not when it was mixed.
        if (voice.Draining && (voice.LastOut < 0 || heard >= voice.LastOut))
        {
            Finish(slot, voice, Terminal.Ended, null);
            return;
        }

        ref var report = ref channel.Reports.Back;
        report.Play = voice.Play;
        var held = heard >= 0 && voice.FirstOut >= 0 && heard >= voice.FirstOut ? voice.FrameAt(heard) : -1;
        if (voice.SeekQueued)
        {
            report.Heard = Heard.Seeking;
            report.Frame = voice.QueuedTarget;
        }
        else if (held >= 0)
        {
            report.Heard = voice.WantPlay ? Heard.Playing : Heard.Paused;
            report.Frame = held;
        }
        else
        {
            report.Frame = voice.Target;
            report.Heard = voice.Kind switch
            {
                EpochKind.Start => voice.WantPlay ? Heard.Starting : Heard.Paused,
                EpochKind.Seek => voice.WantPlay || !Ready(voice) ? Heard.Seeking : Heard.Paused,
                EpochKind.Resume => voice.WantPlay ? Heard.Playing : Heard.Paused,
                _ => throw new ArgumentOutOfRangeException(nameof(voice.Kind), voice.Kind, null),
            };
        }

        channel.Reports.Publish();
    }

    /// <summary>Whether the voice's current epoch has a block ready to play.</summary>
    private bool Ready(MixVoice voice) => Current(voice, voice.Setup!.Ring) != null;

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

/// <summary>One voice as the mixer holds it.</summary>
internal sealed class MixVoice(int history)
{
    public int Play;
    public VoiceSetup? Setup;
    public bool Done;
    public bool WantPlay;
    public bool Stopping;

    /// <summary>Nothing more of it will be mixed (it ended, or its stop faded out); it ends once
    /// <see cref="LastOut"/> is heard.</summary>
    public bool Draining;

    public int SeekApplied;
    public bool SeekQueued;
    public long QueuedTarget;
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

    /// <summary>Whether it is silent and will stay so until asked otherwise.</summary>
    public bool Silent => !Envelope.Moving && Envelope.Target == 0f;

    /// <summary>Whether it needs an output: to be heard, to fade, or for a tail mixed to be heard out.</summary>
    public bool NeedsOutput => WantPlay || Stopping || Draining || Envelope.Moving;

    /// <summary>Whether anything of it may be heard now or as it ramps.</summary>
    public bool Audible => FirstOut >= 0 && !Silent && !Draining;

    public void Start(VoiceSetup setup, in Wanted wanted)
    {
        Play = setup.Play;
        Setup = setup;
        Done = false;
        WantPlay = wanted.Transport == Transport.Playing;
        Stopping = false;
        Draining = false;
        SeekApplied = setup.SeekBase;
        SeekQueued = false;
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
        if (Setup.Loop && source.Frames > 0)
        {
            return frame % source.Frames;
        }

        return Math.Min(frame, source.Frames);
    }
}
