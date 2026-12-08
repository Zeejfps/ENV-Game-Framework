using System.Runtime.InteropServices;
using ZGF.Audio.Output.Wasapi;
using static ZGF.Audio.Output.Wasapi.WasapiNative;

namespace ZGF.Audio.Tests;

/// <summary>WASAPI as a test scripts it: what each call answers, a log of the calls and the thread each came on, and the
/// device, which wakes the output for the room the test gives it and runs its clock by what it consumed.</summary>
internal sealed unsafe class FakeWasapi : IWasapiCalls
{
    private const nint Enumerator = 10;
    private const nint DeviceId = 20;
    private const nint ClientId = 30;
    private const nint RenderId = 40;
    private const nint ClockId = 50;

    private readonly Lock _lock = new();
    private readonly List<(string Call, string? Thread)> _log = [];
    private readonly Dictionary<nint, EventWaitHandle> _events = [];
    private readonly AutoResetEvent _released = new(false);
    private nint _nextEvent = 1000;
    private nint _audioEvent;
    private nint _listener;
    private uint _room;
    private float[] _last = [];
    private long _consumed;
    private ulong _when = 5_000_000;
    private const int Guard = 8;
    private float* _buffer;
    private uint _bufferFrames;

    public int EnterStatus;
    public int EnumeratorStatus;
    public int DefaultStatus;
    public uint MixRate = 48_000;
    public string Name = "Fake Speakers";
    public int InitializeStatus;
    public int StartStatus;
    public uint BufferFrames = 480;
    public long StreamLatency;
    public long Period = 100_000;
    public ulong ClockPerSecond = 384_000;

    /// <summary>What the next padding read answers, once, instead of succeeding.</summary>
    public int NextPaddingStatus;

    /// <summary>While set, the clock stays where it is.</summary>
    public bool ClockStill;

    /// <summary>While set, an initialize waits for it: opening that never returns.</summary>
    public ManualResetEventSlim? HoldInitialize;

    /// <summary>While set, a stop waits for it: letting go that never returns.</summary>
    public ManualResetEventSlim? HoldStop;

    /// <summary>The calls so far, as a copy.</summary>
    public List<string> Log
    {
        get
        {
            lock (_lock)
            {
                return _log.ConvertAll(c => c.Call);
            }
        }
    }

    /// <summary>The threads every call but <see cref="Signal"/> came on.</summary>
    public List<string?> Threads
    {
        get
        {
            lock (_lock)
            {
                return _log.Where(c => c.Call != "Signal").Select(c => c.Thread).ToList();
            }
        }
    }

    /// <summary>Whether the output wrote past a buffer it was given, or released a different size.</summary>
    public bool GuardBroken { get; private set; }

    private void Say(string call)
    {
        lock (_lock)
        {
            _log.Add((call, Thread.CurrentThread.Name));
        }
    }

    public int EnterThread()
    {
        Say("Enter");
        return EnterStatus;
    }

    public void LeaveThread() => Say("Leave");

    public nint RaisePriority()
    {
        Say("Raise");
        return 77;
    }

    public void RestorePriority(nint handle) => Say("Restore");

    public int NewEnumerator(out nint enumerator)
    {
        Say("Enumerator");
        enumerator = EnumeratorStatus == Ok ? Enumerator : 0;
        return EnumeratorStatus;
    }

    public int Listen(nint enumerator, nint listener)
    {
        Say("Listen");
        // As the system may: it holds a reference while registered.
        ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(listener, 1))(listener);
        _listener = listener;
        return Ok;
    }

    public int Unlisten(nint enumerator, nint listener)
    {
        Say("Unlisten");
        ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(listener, 2))(listener);
        Interlocked.CompareExchange(ref _listener, 0, listener);
        return Ok;
    }

    public int DefaultDevice(nint enumerator, out nint device)
    {
        Say("Default");
        device = DefaultStatus == Ok ? DeviceId : 0;
        return DefaultStatus;
    }

    public string DeviceName(nint device)
    {
        Say("Name");
        return Name;
    }

    public int NewClient(nint device, out nint client)
    {
        Say("Client");
        client = ClientId;
        return Ok;
    }

    int IWasapiCalls.MixRate(nint client, out uint rate)
    {
        Say("MixRate");
        rate = MixRate;
        return Ok;
    }

    public int Initialize(nint client, int rate)
    {
        Say($"Initialize {rate}");
        HoldInitialize?.Wait();
        return InitializeStatus;
    }

    public int BufferSize(nint client, out uint frames)
    {
        Say("BufferSize");
        frames = BufferFrames;
        return Ok;
    }

    int IWasapiCalls.StreamLatency(nint client, out long hundredNs)
    {
        hundredNs = StreamLatency;
        return Ok;
    }

    public int DevicePeriod(nint client, out long hundredNs)
    {
        hundredNs = Period;
        return Ok;
    }

    public int SetEventHandle(nint client, nint signal)
    {
        Say("SetEvent");
        _audioEvent = signal;
        return Ok;
    }

    public int RenderClient(nint client, out nint render)
    {
        Say("RenderClient");
        render = RenderId;
        return Ok;
    }

    public int Clock(nint client, out nint clock)
    {
        Say("Clock");
        clock = ClockId;
        return Ok;
    }

    public int ClockFrequency(nint clock, out ulong perSecond)
    {
        perSecond = ClockPerSecond;
        return Ok;
    }

    public int ClockPosition(nint clock, out ulong position, out ulong hundredNs)
    {
        position = (ulong)Interlocked.Read(ref _consumed) * ClockPerSecond / MixRate;
        hundredNs = _when;
        return Ok;
    }

    public int Start(nint client)
    {
        Say("Start");
        return StartStatus;
    }

    public int Stop(nint client)
    {
        Say("Stop");
        HoldStop?.Wait();
        return Ok;
    }

    public int Padding(nint client, out uint frames)
    {
        frames = BufferFrames - _room;
        return Interlocked.Exchange(ref NextPaddingStatus, Ok);
    }

    public int GetBuffer(nint render, uint frames, out float* samples)
    {
        _buffer = (float*)NativeMemory.Alloc((nuint)(frames * 2 + Guard), sizeof(float));
        new Span<float>(_buffer, (int)frames * 2 + Guard).Fill(9f);
        _bufferFrames = frames;
        samples = _buffer;
        return Ok;
    }

    public int ReleaseBuffer(nint render, uint frames, bool silent)
    {
        if (frames != _bufferFrames)
        {
            GuardBroken = true;
        }

        for (var i = (int)frames * 2; i < frames * 2 + Guard; i++)
        {
            GuardBroken |= _buffer[i] != 9f;
        }

        if (silent)
        {
            Say($"Silence {frames}");
        }
        else
        {
            _last = new Span<float>(_buffer, (int)frames * 2).ToArray();
        }

        NativeMemory.Free(_buffer);
        _buffer = null;
        if (!silent)
        {
            _released.Set();
        }

        return Ok;
    }

    public void Release(nint unknown)
    {
        Say(unknown switch
        {
            Enumerator => "Release enumerator",
            DeviceId => "Release device",
            ClientId => "Release client",
            RenderId => "Release render",
            ClockId => "Release clock",
            _ => $"Release {unknown}",
        });
    }

    public nint NewEvent(bool manualReset)
    {
        lock (_lock)
        {
            var id = _nextEvent++;
            _events[id] = manualReset ? new ManualResetEvent(false) : new AutoResetEvent(false);
            return id;
        }
    }

    public void Signal(nint signal)
    {
        Say("Signal");
        Event(signal).Set();
    }

    public void CloseEvent(nint signal) => Say("CloseEvent");

    public Woken Wait(nint audio, nint stop, uint milliseconds)
    {
        return WaitHandle.WaitAny([Event(stop), Event(audio)], (int)milliseconds) switch
        {
            0 => Woken.Stop,
            1 => Woken.Audio,
            WaitHandle.WaitTimeout => Woken.TimedOut,
            _ => Woken.Failed,
        };
    }

    private EventWaitHandle Event(nint id)
    {
        lock (_lock)
        {
            return _events[id];
        }
    }

    /// <summary>Tells the listener the default device changed, as the system's notification thread would.</summary>
    public void ChangeDefault(int flow = FlowRender, int role = RoleConsole)
    {
        var listener = _listener;
        ((delegate* unmanaged[Stdcall]<nint, int, int, char*, int>)Slot(listener, 6))(listener, flow, role, null);
    }

    /// <summary>The device consumed <paramref name="frames"/> and wakes the output with that much room; what it
    /// rendered.</summary>
    public float[] Pull(int frames)
    {
        _released.Reset();
        Wake(frames);
        Assert.True(_released.WaitOne(TimeSpan.FromSeconds(2)), "The output didn't render.");
        return _last;
    }

    /// <summary>The device consumed <paramref name="frames"/> and wakes the output with that much room, not waiting for
    /// it to render.</summary>
    public void Wake(int frames)
    {
        Assert.InRange(frames, 1, (int)BufferFrames);
        if (!ClockStill)
        {
            Interlocked.Add(ref _consumed, frames);
        }

        _when += (ulong)(frames * HundredNsPerSecond / MixRate);
        _room = (uint)frames;
        Event(_audioEvent).Set();
    }
}
