using ZGF.Audio.Engine;
using System.Runtime.InteropServices;
using static ZGF.Audio.Output.CoreAudio.CoreAudioNative;

namespace ZGF.Audio.Output.CoreAudio;

/// <summary>Opens Core Audio's default output unit.</summary>
internal sealed class CoreAudioOutputs(ICoreAudioCalls calls, TimeSpan teardownWait) : IOutputs
{
    public OutputOpen Open(Renderer renderer) => CoreAudioOutput.Open(calls, renderer, teardownWait);
}

/// <summary>One default output unit, given float stereo at the device's own rate (so the unit has nothing to convert
/// but channels), rendering through its callback on Core Audio's thread. A change of default device, of the device's
/// rate, or the device dying makes it <see cref="Lost"/>, and the control thread opens a fresh one.</summary>
internal sealed unsafe class CoreAudioOutput : IOutput
{
    private const int FallbackRate = 48_000;

    /// <summary>What the property listeners say, in native memory: Core Audio doesn't say when a listener removed has
    /// finished running, so this is never freed (two ints per output opened) and a late one never writes to freed
    /// memory.</summary>
    private struct Signals
    {
        public int Lost;
        public int Overloads;
    }

    private readonly ICoreAudioCalls _calls;
    private readonly Renderer _renderer;
    private readonly TimeSpan _teardownWait;
    private readonly nint _unit;
    private readonly uint _device;
    private readonly Signals* _signals;
    private readonly List<(uint Object, uint Selector)> _listening = [];
    private GCHandle _self;
    private int _latencyFrames;

    // The render callback's own, on Core Audio's thread.
    private long _rendered;
    private double _expectedSampleTime = -1;
    private long _clockJumps;

    private CoreAudioOutput(ICoreAudioCalls calls, Renderer renderer, TimeSpan teardownWait, nint unit, uint device,
        int rate, int latencyFrames, string name)
    {
        _calls = calls;
        _renderer = renderer;
        _teardownWait = teardownWait;
        _unit = unit;
        _device = device;
        Rate = rate;
        Device = name;
        _latencyFrames = latencyFrames;
        _signals = (Signals*)NativeMemory.AllocZeroed((nuint)sizeof(Signals));
    }

    public string Device { get; }

    public int Rate { get; }

    public TimeSpan Latency => TimeSpan.FromSeconds((double)Volatile.Read(ref _latencyFrames) / Rate);

    public bool Lost => Volatile.Read(ref _signals->Lost) != 0;

    public long Discontinuities => Volatile.Read(ref _signals->Overloads);

    public long ClockJumps => Interlocked.Read(ref _clockJumps);

    /// <summary>Opens the default output unit as far as starting it: its device, rate and latency read, our format and
    /// callback set, initialized, and listened to. On the control thread.</summary>
    public static OutputOpen Open(ICoreAudioCalls calls, Renderer renderer, TimeSpan teardownWait)
    {
        var status = calls.NewDefaultOutput(out var unit);
        if (status != 0 || unit == 0)
        {
            return new OutputOpen.NoDevice($"There's no audio output ({Describe(status)}).");
        }

        status = calls.CurrentDevice(unit, out var device);
        if (status != 0 || device == UnknownObject)
        {
            calls.Dispose(unit);
            return new OutputOpen.NoDevice("There's no audio output device.");
        }

        var rate = FallbackRate;
        if (calls.NominalRate(device, out var nominal) == 0 && SampleRate.TryOf((long)Math.Round(nominal), out var fits))
        {
            rate = fits.Hertz;
        }

        // A device that won't say its latency is taken to have none: positions then run that much ahead.
        var latency = calls.LatencyFrames(device, out var frames) == 0 ? frames : 0;
        var output = new CoreAudioOutput(calls, renderer, teardownWait, unit, device, rate, latency,
            calls.DeviceName(device));
        return output.Prepare();
    }

    private OutputOpen Prepare()
    {
        _self = GCHandle.Alloc(this);
        var refCon = GCHandle.ToIntPtr(_self);
        var status = _calls.SetFormat(_unit, Rate);
        var step = "set its format";
        if (status == 0)
        {
            status = _calls.SetRenderCallback(_unit, &OnRender, refCon);
            step = "set its callback";
        }

        if (status == 0)
        {
            status = _calls.Initialize(_unit);
            step = "initialize";
        }

        if (status != 0)
        {
            // Nothing renders yet, so all of it can go now.
            _calls.Dispose(_unit);
            _self.Free();
            return new OutputOpen.Failed($"The audio output \"{Device}\" couldn't {step} ({Describe(status)}).");
        }

        // A listener that can't be added only means a change it would have seen is missed.
        Listen(SystemObject, DefaultOutputDevice);
        Listen(_device, NominalSampleRate);
        Listen(_device, DeviceIsAlive);
        Listen(_device, ProcessorOverload);
        return new OutputOpen.Opened(this);
    }

    private void Listen(uint objectId, uint selector)
    {
        if (_calls.Listen(objectId, selector, &OnChange, (nint)_signals) == 0)
        {
            _listening.Add((objectId, selector));
        }
    }

    public string? Start()
    {
        var status = _calls.Start(_unit);
        if (status != 0)
        {
            return $"The audio output \"{Device}\" couldn't start ({Describe(status)}).";
        }

        // Starting may change the device's buffer, so its latency is read again.
        if (_calls.LatencyFrames(_device, out var frames) == 0)
        {
            Volatile.Write(ref _latencyFrames, frames);
        }

        return null;
    }

    /// <summary>Stops the unit and lets it go, on a thread of its own: a call into Core Audio that never returns (its
    /// daemon hung) is abandoned after the wait, and the handle the callback finds us by is then never freed.</summary>
    public void Close()
    {
        using var done = new ManualResetEventSlim();
        var teardown = new Thread(() =>
        {
            for (var i = _listening.Count - 1; i >= 0; i--)
            {
                _calls.Unlisten(_listening[i].Object, _listening[i].Selector, &OnChange, (nint)_signals);
            }

            _calls.Stop(_unit);
            _calls.Uninitialize(_unit);
            _calls.Dispose(_unit);
            done.Set();
        }) { IsBackground = true, Name = "zgf-audio-coreaudio-close" };
        teardown.Start();
        if (done.Wait(_teardownWait))
        {
            // Disposed: the callback can't run again.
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

    [UnmanagedCallersOnly]
    private static int OnChange(uint objectId, uint count, PropertyAddress* addresses, nint clientData)
    {
        var signals = (Signals*)clientData;
        for (var i = 0; i < count; i++)
        {
            if (addresses[i].Selector == ProcessorOverload)
            {
                Interlocked.Increment(ref signals->Overloads);
            }
            else
            {
                Interlocked.Exchange(ref signals->Lost, 1);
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
