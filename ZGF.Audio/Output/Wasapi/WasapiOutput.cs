using System.Globalization;
using System.Runtime.InteropServices;
using ZGF.Audio.Engine;
using static ZGF.Audio.Output.Wasapi.WasapiNative;

namespace ZGF.Audio.Output.Wasapi;

/// <summary>Opens the default device for playing through WASAPI.</summary>
internal sealed class WasapiOutputs(IWasapiCalls calls, TimeSpan answerWait, TimeSpan teardownWait) : IOutputs
{
    public OutputOpen Open(Renderer renderer) => new WasapiOutput(calls, renderer, answerWait, teardownWait).Open();
}

/// <summary>One shared, event-driven stream on the default device for playing, given float stereo at the rate the
/// device mixes at, so Windows converts only channels. Everything WASAPI makes is made, used and let go of on the
/// output's own thread (<c>zgf-audio-wasapi</c>), in the multithreaded apartment: the control thread only waits for its
/// answers (opened, started) and asks it to stop, each within a wait, so a call into WASAPI that never returns holds up
/// neither. The default device changing, or any call failing while it plays (as one does when the device is removed,
/// disabled or its format changed), makes it <see cref="Lost"/>, and the control thread opens a fresh one. What is
/// heard is the stream's clock (<c>IAudioClock</c>) less the silence it began with; the clock standing still for three
/// wakes in a row while time moved on three periods, past the stream's first 100 ms, is counted as a jump.</summary>
internal sealed unsafe class WasapiOutput : IOutput
{
    private const int FallbackRate = 48_000;
    private const uint WakeWaitMilliseconds = 2000;
    private const long FallbackPeriod = HundredNsPerSecond / 100;
    private const long QuietStart = HundredNsPerSecond / 10;

    private const int Opening = 0;
    private const int Answered = 1;
    private const int Abandoned = 2;

    /// <summary>What the listener says, in native memory, never freed (one int per output opened): the listener lives
    /// until WASAPI lets go of it, which may be after this output is gone or never, if its teardown never returns.</summary>
    private struct Signals
    {
        public int Lost;
    }

    private readonly IWasapiCalls _calls;
    private readonly Renderer _renderer;
    private readonly TimeSpan _answerWait;
    private readonly TimeSpan _teardownWait;
    private readonly Signals* _signals;

    private readonly ManualResetEventSlim _answered = new();
    private readonly ManualResetEventSlim _go = new();
    private readonly ManualResetEventSlim _started = new();
    private readonly ManualResetEventSlim _closing = new();
    private readonly ManualResetEventSlim _finished = new();
    private int _answer = Opening;
    private OutputOpen? _opened;
    private string? _notStarted;

    // The output thread's own, but for the stop event, which the control thread sets once the open is answered.
    private bool _entered;
    private nint _priority;
    private nint _enumerator;
    private nint _listener;
    private bool _listening;
    private nint _device;
    private nint _client;
    private nint _render;
    private nint _clock;
    private nint _audioEvent;
    private nint _stopEvent;
    private bool _running;
    private uint _bufferFrames;
    private ulong _clockPerSecond;
    private long _period = FallbackPeriod;
    private ulong _silence;

    private bool _clockSeen;
    private ulong _clockStart;
    private ulong _lastPosition;
    private ulong _lastWhen;
    private ulong _stillSince;
    private int _stillWakes;
    private bool _stillCounted;
    private long _clockJumps;

    public WasapiOutput(IWasapiCalls calls, Renderer renderer, TimeSpan answerWait, TimeSpan teardownWait)
    {
        _calls = calls;
        _renderer = renderer;
        _answerWait = answerWait;
        _teardownWait = teardownWait;
        _signals = (Signals*)NativeMemory.AllocZeroed((nuint)sizeof(Signals));
    }

    public string Device { get; private set; } = "";

    public int Rate { get; private set; } = FallbackRate;

    public TimeSpan Latency { get; private set; }

    public bool Lost => Volatile.Read(ref _signals->Lost) != 0;

    /// <summary>None: WASAPI says of no gap that it was certainly heard.</summary>
    public long Discontinuities => 0;

    public long ClockJumps => Interlocked.Read(ref _clockJumps);

    /// <summary>Starts the output thread and waits for it to open the stream; one that doesn't answer in time is
    /// abandoned, and lets go of what it opened itself when it does.</summary>
    public OutputOpen Open()
    {
        var thread = new Thread(Run) { IsBackground = true, Name = "zgf-audio-wasapi", Priority = ThreadPriority.Highest };
        thread.Start();
        if (!_answered.Wait(_answerWait) && Interlocked.CompareExchange(ref _answer, Abandoned, Opening) == Opening)
        {
            return new OutputOpen.Failed(
                $"The audio output didn't open within {_answerWait.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture)} s.");
        }

        return Volatile.Read(ref _opened) ?? throw new InvalidOperationException("The audio output answered nothing.");
    }

    public string? Start()
    {
        _go.Set();
        if (!_started.Wait(_answerWait))
        {
            return $"The audio output \"{Device}\" didn't start in time.";
        }

        return Volatile.Read(ref _notStarted);
    }

    public void Refresh(DateTimeOffset now)
    {
    }

    /// <summary>Asks the output thread to stop and let go, and waits for it within the teardown wait; one that doesn't
    /// finish is abandoned, its thread and what it holds left as they are.</summary>
    public void Close()
    {
        // Before the thread may go on to close the event.
        if (_stopEvent != 0)
        {
            _calls.Signal(_stopEvent);
        }

        _closing.Set();
        _go.Set();
        _finished.Wait(_teardownWait);
    }

    private void Run()
    {
        try
        {
            RunOnThread();
        }
        // Out of this thread an exception would end the process: the output is lost instead, and what it holds is left.
        catch (Exception e)
        {
            Interlocked.Exchange(ref _signals->Lost, 1);
            Answer(new OutputOpen.Failed($"The audio output failed: {e.Message}"));
            if (!_started.IsSet)
            {
                Volatile.Write(ref _notStarted, $"The audio output failed: {e.Message}");
                _started.Set();
            }
        }
        finally
        {
            _finished.Set();
        }
    }

    private void RunOnThread()
    {
        var opened = OpenOnThread();
        if (opened is not OutputOpen.Opened)
        {
            TearDown();
            Answer(opened);
            return;
        }

        if (!Answer(opened))
        {
            TearDown();
            return;
        }

        _go.Wait();
        if (!_closing.IsSet)
        {
            var notStarted = StartOnThread();
            Volatile.Write(ref _notStarted, notStarted);
            _started.Set();
            if (notStarted == null)
            {
                Feed();
            }
        }

        // The stop event stays open until the control thread has set it.
        _closing.Wait();
        TearDown();
    }

    /// <summary>Gives the control thread its answer, unless it gave up waiting; whether it was given.</summary>
    private bool Answer(OutputOpen opened)
    {
        if (Volatile.Read(ref _answer) != Opening)
        {
            return false;
        }

        Volatile.Write(ref _opened, opened);
        if (Interlocked.CompareExchange(ref _answer, Answered, Opening) != Opening)
        {
            return false;
        }

        _answered.Set();
        return true;
    }

    private OutputOpen OpenOnThread()
    {
        var status = _calls.EnterThread();
        if (status < 0)
        {
            return new OutputOpen.Failed($"The audio output couldn't use COM ({Describe(status)}).");
        }

        _entered = true;
        _priority = _calls.RaisePriority();
        status = _calls.NewEnumerator(out _enumerator);
        if (status != Ok || _enumerator == 0)
        {
            _enumerator = 0;
            return new OutputOpen.NoDevice($"There's no audio output ({Describe(status)}).");
        }

        // Listened to before the default is read, so a change from here on is seen. One that can't be added only means
        // a change is missed until the device fails.
        _listener = EndpointListener.Create(&_signals->Lost);
        _listening = _calls.Listen(_enumerator, _listener) == Ok;
        status = _calls.DefaultDevice(_enumerator, out _device);
        if (status != Ok || _device == 0)
        {
            _device = 0;
            return new OutputOpen.NoDevice(status is Ok or NotFound
                ? "There's no audio output device."
                : $"There's no audio output device ({Describe(status)}).");
        }

        Device = _calls.DeviceName(_device);
        status = _calls.NewClient(_device, out _client);
        if (status != Ok || _client == 0)
        {
            _client = 0;
            return Couldnt("be activated", status);
        }

        if (_calls.MixRate(_client, out var mix) == Ok && SampleRate.TryOf(mix, out var fits))
        {
            Rate = fits.Hertz;
        }

        status = _calls.Initialize(_client, Rate);
        if (status != Ok)
        {
            return Couldnt("initialize", status);
        }

        status = _calls.BufferSize(_client, out _bufferFrames);
        if (status != Ok || _bufferFrames == 0)
        {
            return Couldnt("say its buffer's size", status);
        }

        _audioEvent = _calls.NewEvent(manualReset: false);
        _stopEvent = _calls.NewEvent(manualReset: true);
        if (_audioEvent == 0 || _stopEvent == 0)
        {
            return new OutputOpen.Failed("The audio output couldn't make its events.");
        }

        status = _calls.SetEventHandle(_client, _audioEvent);
        if (status != Ok)
        {
            return Couldnt("set its event", status);
        }

        status = _calls.RenderClient(_client, out _render);
        if (status != Ok || _render == 0)
        {
            _render = 0;
            return Couldnt("give its buffer", status);
        }

        status = _calls.Clock(_client, out _clock);
        if (status != Ok || _clock == 0)
        {
            _clock = 0;
            return Couldnt("give its clock", status);
        }

        status = _calls.ClockFrequency(_clock, out _clockPerSecond);
        if (status != Ok || _clockPerSecond == 0)
        {
            return Couldnt("say its clock's frequency", status);
        }

        // Neither is needed to play: a stream that won't say its latency is taken to have none, and one that won't say
        // its period is taken to wake every 10 ms.
        if (_calls.StreamLatency(_client, out var streamLatency) != Ok || streamLatency < 0)
        {
            streamLatency = 0;
        }

        if (_calls.DevicePeriod(_client, out var period) == Ok && period > 0)
        {
            _period = period;
        }

        Latency = TimeSpan.FromSeconds((double)_bufferFrames / Rate + (double)streamLatency / HundredNsPerSecond);
        return new OutputOpen.Opened(this);
    }

    private OutputOpen Couldnt(string step, int status) =>
        new OutputOpen.Failed($"The audio output \"{Device}\" couldn't {step} ({Describe(status)}).");

    /// <summary>Fills the buffer with silence, so the device has it to play until the first event, then starts.</summary>
    private string? StartOnThread()
    {
        var status = _calls.GetBuffer(_render, _bufferFrames, out _);
        if (status == Ok)
        {
            status = _calls.ReleaseBuffer(_render, _bufferFrames, silent: true);
        }

        if (status != Ok)
        {
            return $"The audio output \"{Device}\" couldn't fill its buffer ({Describe(status)}).";
        }

        _silence = _bufferFrames;
        status = _calls.Start(_client);
        if (status != Ok)
        {
            return $"The audio output \"{Device}\" couldn't start ({Describe(status)}).";
        }

        _running = true;
        return null;
    }

    /// <summary>Each time the device wants more, renders what its buffer has room for, until asked to stop or the
    /// stream fails.</summary>
    private void Feed()
    {
        while (true)
        {
            switch (_calls.Wait(_audioEvent, _stopEvent, WakeWaitMilliseconds))
            {
                case Woken.Stop:
                    return;
                case Woken.Audio:
                    if (!FeedOnce())
                    {
                        Interlocked.Exchange(ref _signals->Lost, 1);
                        return;
                    }

                    break;
                case Woken.TimedOut:
                case Woken.Failed:
                    Interlocked.Exchange(ref _signals->Lost, 1);
                    return;
                default:
                    throw new InvalidOperationException("Unknown wake.");
            }
        }
    }

    /// <summary>Renders into the room the buffer has; false if the stream failed.</summary>
    private bool FeedOnce()
    {
        if (_calls.Padding(_client, out var padding) != Ok || padding > _bufferFrames)
        {
            return false;
        }

        var status = _calls.ClockPosition(_clock, out var position, out var when);
        if (status == DeviceInvalidated)
        {
            return false;
        }

        var heard = -1L;
        if (status == Ok)
        {
            Watch(position, when);
            heard = HeardAt(position);
        }

        var room = _bufferFrames - padding;
        if (room == 0)
        {
            return true;
        }

        if (_calls.GetBuffer(_render, room, out var samples) != Ok || samples == null)
        {
            return false;
        }

        _renderer.Render(new Span<float>(samples, (int)room * 2), heard);
        return _calls.ReleaseBuffer(_render, room, silent: false) == Ok;
    }

    /// <summary>The frame rendered that the clock's <paramref name="position"/> is at, or −1 while it is still in the
    /// silence the stream began with.</summary>
    private long HeardAt(ulong position)
    {
        var played = (UInt128)position * (uint)Rate / _clockPerSecond;
        if (played < _silence)
        {
            return -1;
        }

        var heard = played - _silence;
        return heard > long.MaxValue ? long.MaxValue : (long)heard;
    }

    /// <summary>Counts the clock standing still: three wakes in a row at the same position while three periods passed,
    /// once each time it stops, and never in the stream's first 100 ms (a stream may start at 0 and stay there a
    /// while, and two readings may be equal).</summary>
    private void Watch(ulong position, ulong when)
    {
        if (!_clockSeen)
        {
            _clockSeen = true;
            _clockStart = when;
        }
        else if (position == _lastPosition)
        {
            if (_stillWakes == 0)
            {
                _stillSince = _lastWhen;
            }

            _stillWakes++;
            if (!_stillCounted && _stillWakes >= 3 && (long)(when - _stillSince) >= 3 * _period
                && (long)(when - _clockStart) >= QuietStart)
            {
                Interlocked.Increment(ref _clockJumps);
                _stillCounted = true;
            }
        }
        else
        {
            _stillWakes = 0;
            _stillCounted = false;
        }

        _lastPosition = position;
        _lastWhen = when;
    }

    /// <summary>Lets go of all it made, in the order made undone, on the thread that made it.</summary>
    private void TearDown()
    {
        if (_running)
        {
            _calls.Stop(_client);
        }

        if (_listening)
        {
            _calls.Unlisten(_enumerator, _listener);
        }

        if (_listener != 0)
        {
            EndpointListener.Unhold(_listener);
        }

        foreach (var unknown in (ReadOnlySpan<nint>)[_clock, _render, _client, _device, _enumerator])
        {
            if (unknown != 0)
            {
                _calls.Release(unknown);
            }
        }

        if (_audioEvent != 0)
        {
            _calls.CloseEvent(_audioEvent);
        }

        if (_stopEvent != 0)
        {
            _calls.CloseEvent(_stopEvent);
        }

        if (_priority != 0)
        {
            _calls.RestorePriority(_priority);
        }

        if (_entered)
        {
            _calls.LeaveThread();
        }
    }

    internal static string Describe(int status) => $"0x{status:X8}";
}
