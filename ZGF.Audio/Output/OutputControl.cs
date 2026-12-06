using ZGF.Audio.Engine;

namespace ZGF.Audio.Output;

internal enum OutputKind
{
    Idle,
    Opening,
    Running,
    Lost,
    NoDevice,
    Failed,
}

/// <summary>The output as the control thread last published it.</summary>
internal struct OutputReport
{
    public OutputKind Kind;
    public string? Device;
    public int Rate;

    public TimeSpan Latency;
    public string? Why;
}

/// <summary>Opens, closes and reopens the device, and owns the mixer while no output renders. One thread only
/// (<c>zgf-audio-control</c>, or a test calling <see cref="Step"/>).</summary>
internal sealed class OutputControl
{
    private static readonly TimeSpan GateWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(2);

    private readonly Mixer _mixer;
    private readonly IOutputs _outputs;
    private readonly IOutputs? _silent;
    private readonly TimeProvider _time;
    private readonly TimeSpan _idleRelease;
    private readonly TripleBuffer<OutputReport> _reports;
    private readonly MixerCounters _counters;
    private IOutput? _output;
    private Renderer? _renderer;
    private TimeSpan _latencySaid;
    private long _discontinuitiesSeen;
    private long _clockJumpsSeen;

    /// <summary>The gate of <see cref="_output"/>: each output gets its own, and one whose output is gone stays shut, so a
    /// late call from an old output never reaches the mixer again.</summary>
    private Gate? _gate;
    private OutputKind _kind = OutputKind.Idle;
    private DateTimeOffset _quietSince;
    private DateTimeOffset _retryAt;
    private bool _failed;

    public OutputControl(Mixer mixer, IOutputs outputs, IOutputs? silent, TimeProvider time, TimeSpan idleRelease,
        TripleBuffer<OutputReport> reports, MixerCounters counters)
    {
        _counters = counters;
        _mixer = mixer;
        _outputs = outputs;
        _silent = silent;
        _time = time;
        _idleRelease = idleRelease;
        _reports = reports;
        _retryAt = time.GetUtcNow();
    }

    public void Step()
    {
        if (_failed)
        {
            return;
        }

        var now = _time.GetUtcNow();
        if (_output != null)
        {
            Count(_output);
        }

        if (_output != null && _renderer!.Fault != null)
        {
            var why = _renderer.Fault;
            if (Close())
            {
                _failed = true;
                Publish(OutputKind.Failed, why: why);
            }

            return;
        }

        if (_output != null && !_output.Lost)
        {
            _output.Refresh(now);
            if (_output.Latency != _latencySaid)
            {
                _latencySaid = _output.Latency;
                Publish(OutputKind.Running, _output.Device, _output.Rate, _latencySaid);
            }
        }

        if (_output != null && _output.Lost)
        {
            if (!Close())
            {
                return;
            }

            Publish(OutputKind.Lost);
            _retryAt = now;
        }

        if (_output == null)
        {
            // No output renders: the mixer is this thread's, and what is wanted still applies.
            _mixer.Render(Span<float>.Empty, -1);
            if (_mixer.Active > 0 && now >= _retryAt)
            {
                Open(now);
            }

            return;
        }

        if (_mixer.Active > 0)
        {
            _quietSince = now;
        }
        else if (now - _quietSince >= _idleRelease)
        {
            if (Close())
            {
                Publish(OutputKind.Idle);
            }
        }
    }

    /// <summary>Whether a render never left a gate: the mixer is then kept as it is, given to no one.</summary>
    public bool Failed => _failed;

    /// <summary>Lets the device go for good, as the engine is disposed.</summary>
    public void Shutdown()
    {
        if (_output != null && !_failed)
        {
            Close();
        }
    }

    private void Open(DateTimeOffset now)
    {
        Publish(OutputKind.Opening);
        var gate = new Gate();
        var renderer = new Renderer(_mixer, gate);
        var open = _outputs.Open(renderer);
        if (open is OutputOpen.NoDevice && _silent != null)
        {
            open = _silent.Open(renderer);
        }

        switch (open)
        {
            case OutputOpen.Opened opened:
                _output = opened.Output;
                _gate = gate;
                _renderer = renderer;
                _discontinuitiesSeen = 0;
                _clockJumpsSeen = 0;
                _mixer.Attach(_output.Rate);
                gate.Open();
                var notStarted = _output.Start();
                if (notStarted != null)
                {
                    if (Close())
                    {
                        _retryAt = now + RetryAfter;
                        Publish(OutputKind.NoDevice, why: notStarted);
                    }

                    break;
                }

                _quietSince = now;
                _latencySaid = _output.Latency;
                Publish(OutputKind.Running, _output.Device, _output.Rate, _latencySaid);
                break;
            case OutputOpen.NoDevice none:
                _retryAt = now + RetryAfter;
                Publish(OutputKind.NoDevice, why: none.Why);
                break;
            case OutputOpen.Failed failed:
                _retryAt = now + RetryAfter;
                Publish(OutputKind.NoDevice, why: failed.Why);
                break;
            default:
                throw new InvalidOperationException($"Unknown open result {open}.");
        }
    }

    /// <summary>Closes the gate and the output; false, and the engine failed, if a render never left the gate (the mixer
    /// is then kept as it is and never touched again).</summary>
    private bool Close()
    {
        var output = _output!;
        if (!_gate!.Close(GateWait))
        {
            _failed = true;
            Publish(OutputKind.Failed, why: "The audio output stopped answering.");
            return false;
        }

        output.Close();
        Count(output);
        _output = null;
        _gate = null;
        _renderer = null;
        return true;
    }

    /// <summary>Adds what <paramref name="output"/> counted since last asked to the engine's counts.</summary>
    private void Count(IOutput output)
    {
        var discontinuities = output.Discontinuities;
        var jumps = output.ClockJumps;
        Interlocked.Add(ref _counters.Discontinuities, discontinuities - _discontinuitiesSeen);
        Interlocked.Add(ref _counters.ClockJumps, jumps - _clockJumpsSeen);
        _discontinuitiesSeen = discontinuities;
        _clockJumpsSeen = jumps;
    }

    private void Publish(OutputKind kind, string? device = null, int rate = 0, TimeSpan latency = default,
        string? why = null)
    {
        _kind = kind;
        ref var report = ref _reports.Back;
        report.Kind = kind;
        report.Device = device;
        report.Rate = rate;
        report.Latency = latency;
        report.Why = why;
        _reports.Publish();
    }

    internal OutputKind Kind => _kind;
}
