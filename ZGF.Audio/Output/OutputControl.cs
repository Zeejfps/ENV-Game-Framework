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
    private readonly Gate _gate;
    private readonly Renderer _renderer;
    private readonly IOutputs _outputs;
    private readonly IOutputs? _silent;
    private readonly TimeProvider _time;
    private readonly TimeSpan _idleRelease;
    private readonly TripleBuffer<OutputReport> _reports;
    private IOutput? _output;
    private OutputKind _kind = OutputKind.Idle;
    private DateTimeOffset _quietSince;
    private DateTimeOffset _retryAt;
    private bool _failed;

    public OutputControl(Mixer mixer, IOutputs outputs, IOutputs? silent, TimeProvider time, TimeSpan idleRelease,
        TripleBuffer<OutputReport> reports)
    {
        _mixer = mixer;
        _gate = new Gate();
        _renderer = new Renderer(mixer, _gate);
        _outputs = outputs;
        _silent = silent;
        _time = time;
        _idleRelease = idleRelease;
        _reports = reports;
        _retryAt = time.GetUtcNow();
    }

    internal Gate Gate => _gate;

    public void Step()
    {
        if (_failed)
        {
            return;
        }

        var now = _time.GetUtcNow();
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
        var open = _outputs.Open(_renderer);
        if (open is OutputOpen.NoDevice noDevice && _silent != null)
        {
            open = _silent.Open(_renderer);
        }

        switch (open)
        {
            case OutputOpen.Opened opened:
                _output = opened.Output;
                _mixer.Attach(_output.Rate);
                _gate.Open();
                _output.Start();
                _quietSince = now;
                Publish(OutputKind.Running, _output.Device, _output.Rate, _output.Latency);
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
        if (!_gate.Close(GateWait))
        {
            _failed = true;
            Publish(OutputKind.Failed, why: "The audio output stopped answering.");
            return false;
        }

        output.Close();
        _output = null;
        return true;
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
