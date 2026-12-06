using System.Runtime.InteropServices;
using ZGF.Audio.Engine;
using static ZGF.Audio.Output.CoreAudio.CoreAudioNative;

namespace ZGF.Audio.Output.CoreAudio;

/// <summary>Opens Core Audio's default output unit.</summary>
internal sealed class CoreAudioOutputs(ICoreAudioCalls calls, TimeSpan teardownWait) : IOutputs
{
    public OutputOpen Open(Renderer renderer) => new CoreAudioOutput(calls, renderer, teardownWait).Open();
}

/// <summary>One default output unit, given float stereo at the device's own rate (so the unit has nothing to convert
/// but channels), rendering through its callback on Core Audio's thread. Each fact it reads is listened to before it is
/// read, so a change at any moment after is seen: a change of default device, of the device's rate, or the device
/// dying makes it <see cref="Lost"/> and the control thread opens a fresh one; a change in what makes up its latency is
/// read again on the control thread (<see cref="Refresh"/>). Every unit it makes, opened or not, is let go of by
/// <see cref="Release"/>, on a thread of its own and within a wait.</summary>
internal sealed unsafe class CoreAudioOutput : IOutput
{
    private const int FallbackRate = 48_000;
    private static readonly TimeSpan ReadAgainAfter = TimeSpan.FromSeconds(1);

    /// <summary>What the property listeners say, in native memory: Core Audio doesn't say when a listener removed has
    /// finished running, so this is never freed (three ints per output opened) and a late one never writes to freed
    /// memory.</summary>
    private struct Signals
    {
        public int Lost;
        public int LatencyStale;
        public int Overloads;
    }

    private readonly ICoreAudioCalls _calls;
    private readonly Renderer _renderer;
    private readonly TimeSpan _teardownWait;
    private readonly Signals* _signals;
    private readonly List<(uint Object, uint Selector, uint Scope)> _listening = [];
    private nint _unit;
    private bool _initialized;
    private uint _device;

    /// <summary>The device's own rate, which its latency is counted at; 0 if it wouldn't say.</summary>
    private double _deviceRate;

    /// <summary>The handle the callback finds this by, once made; freed only when the unit is known disposed.</summary>
    private GCHandle _self;

    /// <summary>The device's part of the latency as last read successfully, and the unit's own (read once, as it
    /// opens: its converter doesn't change while it runs).</summary>
    private double _deviceSeconds;

    private double _unitSeconds;
    private int _latencyFrames;

    // Reading the device's latency again, off the control thread: one read at a time, a failed one tried again after a
    // wait, and a read that finishes after the output is let go of changes nothing.
    private int _reading;
    private int _readFailed;
    private int _retired;
    private DateTimeOffset _readAgainAt;

    // The render callback's own, on Core Audio's thread.
    private long _rendered;
    private double _expectedSampleTime = -1;
    private long _clockJumps;

    public CoreAudioOutput(ICoreAudioCalls calls, Renderer renderer, TimeSpan teardownWait)
    {
        _calls = calls;
        _renderer = renderer;
        _teardownWait = teardownWait;
        _signals = (Signals*)NativeMemory.AllocZeroed((nuint)sizeof(Signals));
    }

    public string Device { get; private set; } = "";

    public int Rate { get; private set; } = FallbackRate;

    public TimeSpan Latency => TimeSpan.FromSeconds((double)Volatile.Read(ref _latencyFrames) / Rate);

    public bool Lost => Volatile.Read(ref _signals->Lost) != 0;

    public long Discontinuities => Volatile.Read(ref _signals->Overloads);

    public long ClockJumps => Interlocked.Read(ref _clockJumps);

    /// <summary>Makes the default output unit ready to start: its device found and listened to, the device's rate,
    /// name and latency read, our format and callback set, initialized. On the control thread. Whatever it made before
    /// a step failed is released.</summary>
    public OutputOpen Open()
    {
        // The default device first: a change from here on, even before the unit picks its device, is seen.
        Listen(SystemObject, DefaultOutputDevice, ObjectScopeGlobal);
        var status = _calls.NewDefaultOutput(out _unit);
        if (status != 0 || _unit == 0)
        {
            _unit = 0;
            Release();
            return new OutputOpen.NoDevice($"There's no audio output ({Describe(status)}).");
        }

        status = _calls.CurrentDevice(_unit, out _device);
        if (status != 0 || _device == UnknownObject)
        {
            Release();
            return new OutputOpen.NoDevice("There's no audio output device.");
        }

        // The device's facts are listened to before they are read.
        Listen(_device, NominalSampleRate, ObjectScopeGlobal);
        Listen(_device, DeviceIsAlive, ObjectScopeGlobal);
        Listen(_device, ProcessorOverload, ObjectScopeGlobal);
        Listen(_device, BufferFrameSize, ObjectScopeGlobal);
        Listen(_device, CoreAudioNative.Latency, ObjectScopeOutput);
        Listen(_device, SafetyOffset, ObjectScopeOutput);
        if (_calls.NominalRate(_device, out var nominal) == 0 && nominal > 0)
        {
            _deviceRate = nominal;
            if (SampleRate.TryOf((long)Math.Round(nominal), out var fits))
            {
                Rate = fits.Hertz;
            }
        }

        Device = _calls.DeviceName(_device);
        _self = GCHandle.Alloc(this);
        status = _calls.SetFormat(_unit, Rate);
        var step = "set its format";
        if (status == 0)
        {
            status = _calls.SetRenderCallback(_unit, &OnRender, GCHandle.ToIntPtr(_self));
            step = "set its callback";
        }

        if (status == 0)
        {
            status = _calls.Initialize(_unit);
            step = "initialize";
        }

        if (status != 0)
        {
            Release();
            return new OutputOpen.Failed($"The audio output \"{Device}\" couldn't {step} ({Describe(status)}).");
        }

        _initialized = true;
        // A unit or device that won't say its latency is taken to have none: positions then run that much ahead.
        if (_calls.UnitLatency(_unit, out var unit) == 0 && unit > 0 && double.IsFinite(unit))
        {
            _unitSeconds = unit;
        }

        if (ReadDeviceSeconds(out var device))
        {
            _deviceSeconds = device;
        }
        else
        {
            // Tried again by Refresh, as after a change.
            _signals->LatencyStale = 1;
        }

        SetLatency();
        return new OutputOpen.Opened(this);
    }

    public string? Start()
    {
        var status = _calls.Start(_unit);
        if (status != 0)
        {
            return $"The audio output \"{Device}\" couldn't start ({Describe(status)}).";
        }

        // Starting may change the device's buffer: read again, as for any change.
        Interlocked.Exchange(ref _signals->LatencyStale, 1);
        return null;
    }

    /// <summary>If the device said its latency changed, reads it again on the thread pool, never here: a call into Core
    /// Audio may stall, and the control thread must stay free to close and reopen. The read touches only the device,
    /// never the unit, so it is safe after the unit is let go of; its result is then dropped.</summary>
    public void Refresh(DateTimeOffset now)
    {
        if (Volatile.Read(ref _reading) != 0)
        {
            return;
        }

        if (Interlocked.Exchange(ref _readFailed, 0) != 0)
        {
            _readAgainAt = now + ReadAgainAfter;
            Interlocked.Exchange(ref _signals->LatencyStale, 1);
        }

        if (now < _readAgainAt || Interlocked.Exchange(ref _signals->LatencyStale, 0) == 0)
        {
            return;
        }

        Volatile.Write(ref _reading, 1);
        ThreadPool.UnsafeQueueUserWorkItem(static output => output.ReadInBackground(), this, preferLocal: false);
    }

    private void ReadInBackground()
    {
        if (ReadDeviceSeconds(out var seconds))
        {
            if (Volatile.Read(ref _retired) == 0)
            {
                Volatile.Write(ref _deviceSeconds, seconds);
                SetLatency();
            }
        }
        else
        {
            // The last good reading stands until a read succeeds.
            Volatile.Write(ref _readFailed, 1);
        }

        Volatile.Write(ref _reading, 0);
    }

    public void Close() => Release();

    /// <summary>The device's latency in seconds: its latency, safety offset and buffer, and its first output stream's
    /// latency, in frames counted at its own rate. False if any part couldn't be read (a device with no stream has none
    /// to add, which is no failure), so a partial sum never replaces a whole one.</summary>
    private bool ReadDeviceSeconds(out double seconds)
    {
        seconds = 0;
        if (_calls.FrameProperty(_device, CoreAudioNative.Latency, ObjectScopeOutput, out var latency) != 0
            || _calls.FrameProperty(_device, SafetyOffset, ObjectScopeOutput, out var safety) != 0
            || _calls.FrameProperty(_device, BufferFrameSize, ObjectScopeGlobal, out var buffer) != 0
            || _calls.FirstOutputStream(_device, out var stream) != 0)
        {
            return false;
        }

        uint streamLatency = 0;
        if (stream != UnknownObject
            && _calls.FrameProperty(stream, CoreAudioNative.Latency, ObjectScopeGlobal, out streamLatency) != 0)
        {
            return false;
        }

        var frames = (double)latency + safety + buffer + streamLatency;
        seconds = frames / (_deviceRate > 0 ? _deviceRate : Rate);
        return true;
    }

    /// <summary>Frames between one rendered and its being heard, in this output's frames.</summary>
    private void SetLatency()
    {
        var seconds = Volatile.Read(ref _deviceSeconds) + _unitSeconds;
        Volatile.Write(ref _latencyFrames, (int)Math.Min(int.MaxValue, Math.Round(seconds * Rate)));
    }

    private void Listen(uint objectId, uint selector, uint scope)
    {
        // One that can't be added only means a change it would have seen is missed.
        if (_calls.Listen(objectId, selector, scope, &OnChange, (nint)_signals) == 0)
        {
            _listening.Add((objectId, selector, scope));
        }
    }

    /// <summary>Lets go of all this made, whether it opened or not, on a thread of its own: the listeners, then the unit
    /// (stopped, uninitialized, disposed). A call into Core Audio that never returns (its daemon hung) is abandoned
    /// after the wait. The handle the callback finds this by is freed only once the unit is disposed, which is when
    /// the callback can't run again; otherwise it is kept, so a late callback finds a shut gate and plays
    /// silence.</summary>
    private void Release()
    {
        Volatile.Write(ref _retired, 1);
        var disposed = 0;
        using var done = new ManualResetEventSlim();
        var teardown = new Thread(() =>
        {
            for (var i = _listening.Count - 1; i >= 0; i--)
            {
                var (objectId, selector, scope) = _listening[i];
                _calls.Unlisten(objectId, selector, scope, &OnChange, (nint)_signals);
            }

            if (_unit != 0 && _initialized)
            {
                // Their failures change nothing: only the dispose decides whether the callback can run again.
                _calls.Stop(_unit);
                _calls.Uninitialize(_unit);
            }

            if (_unit == 0 || _calls.Dispose(_unit) == 0)
            {
                Volatile.Write(ref disposed, 1);
            }

            done.Set();
        }) { IsBackground = true, Name = "zgf-audio-coreaudio-close" };
        teardown.Start();
        if (done.Wait(_teardownWait) && Volatile.Read(ref disposed) == 1 && _self.IsAllocated)
        {
            _self.Free();
        }
    }

    /// <summary>Renders into Core Audio's buffer. On its thread; never allocates, never throws.</summary>
    internal void Render(uint* flags, TimeStamp* time, uint frames, BufferList* data)
    {
        if (data == null || data->NumberBuffers != 1 || data->First.Data == null || data->First.NumberChannels != 2)
        {
            Silence(flags, data);
            return;
        }

        if (time != null && (time->Flags & TimeStampSampleTimeValid) != 0)
        {
            if (_expectedSampleTime >= 0 && Math.Abs(time->SampleTime - _expectedSampleTime) >= 1)
            {
                Interlocked.Increment(ref _clockJumps);
            }

            _expectedSampleTime = time->SampleTime + frames;
        }

        var fit = (int)Math.Min(frames, data->First.DataByteSize / (2 * sizeof(float)));
        var heard = _rendered - Volatile.Read(ref _latencyFrames);
        _renderer.Render(new Span<float>(data->First.Data, fit * 2), heard >= 0 ? heard : -1);
        _rendered += fit;
    }

    [UnmanagedCallersOnly]
    private static int OnRender(nint refCon, uint* flags, TimeStamp* time, uint bus, uint frames, BufferList* data)
    {
        try
        {
            if (GCHandle.FromIntPtr(refCon).Target is CoreAudioOutput output)
            {
                output.Render(flags, time, frames, data);
                return 0;
            }
        }
        // Nothing may escape into Core Audio's thread: the process would end. The renderer keeps its own faults; this is
        // for anything else, and it plays silence.
        catch
        {
        }

        Silence(flags, data);
        return 0;
    }

    /// <summary>What changed, by selector: Core Audio may pass properties not listened for, which are ignored.</summary>
    [UnmanagedCallersOnly]
    private static int OnChange(uint objectId, uint count, PropertyAddress* addresses, nint clientData)
    {
        var signals = (Signals*)clientData;
        for (var i = 0; i < count; i++)
        {
            switch (addresses[i].Selector)
            {
                case DefaultOutputDevice:
                case NominalSampleRate:
                case DeviceIsAlive:
                    Interlocked.Exchange(ref signals->Lost, 1);
                    break;
                case BufferFrameSize:
                case CoreAudioNative.Latency:
                case SafetyOffset:
                    Interlocked.Exchange(ref signals->LatencyStale, 1);
                    break;
                case ProcessorOverload:
                    Interlocked.Increment(ref signals->Overloads);
                    break;
            }
        }

        return 0;
    }

    private static void Silence(uint* flags, BufferList* data)
    {
        if (data != null)
        {
            var buffers = &data->First;
            for (var i = 0; i < data->NumberBuffers; i++)
            {
                if (buffers[i].Data != null)
                {
                    new Span<byte>(buffers[i].Data, (int)buffers[i].DataByteSize).Clear();
                }
            }
        }

        if (flags != null)
        {
            *flags |= RenderActionOutputIsSilence;
        }
    }

    /// <summary>A status as Core Audio's four-character code where it is one, else its number.</summary>
    internal static string Describe(int status)
    {
        Span<char> code = stackalloc char[4];
        for (var i = 0; i < 4; i++)
        {
            var c = (char)((status >> (24 - 8 * i)) & 0xFF);
            if (c < ' ' || c > '~')
            {
                return status.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            code[i] = c;
        }

        return $"'{code}'";
    }
}
