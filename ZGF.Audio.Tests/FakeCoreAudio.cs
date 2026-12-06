using System.Runtime.InteropServices;
using ZGF.Audio.Output.CoreAudio;
using static ZGF.Audio.Output.CoreAudio.CoreAudioNative;

namespace ZGF.Audio.Tests;

/// <summary>Core Audio as a test scripts it: what each call answers, a log of the calls and the thread each came on,
/// and the device's callback, which the test pulls through the very function pointer the output registered.</summary>
internal sealed unsafe class FakeCoreAudio : ICoreAudioCalls
{
    private readonly Lock _lock = new();
    private readonly List<(uint Object, uint Selector, uint Scope, nint Proc, nint Data)> _listeners = [];
    private nint _render;
    private nint _refCon;
    private nint _nextUnit = 100;
    private double _sampleTime;

    public int NewStatus;
    public uint Device = 7;
    public int RateStatus;
    public double Rate = 48_000;
    public int Latency;

    /// <summary>How many latency reads to fail from now.</summary>
    public int FailLatencyReads;

    private const uint StreamId = 70;

    /// <summary>Whether the device has an output stream, and its latency.</summary>
    public bool HasStream;

    public int StreamLatency;

    /// <summary>How many reads of the stream's latency to fail from now.</summary>
    public int FailStreamReads;

    /// <summary>Reads of the stream's latency made: the last part of a whole reading.</summary>
    public int StreamReads;

    /// <summary>The next latency read waits for this, then it is cleared: a call into Core Audio stalling.</summary>
    public ManualResetEventSlim? HoldNextLatency;

    /// <summary>Latency reads made, on any thread.</summary>
    public int LatencyReads;
    public double UnitSeconds;
    public string Name = "Fake Speakers";
    public int InitializeStatus;
    public int StartStatus;
    public int DisposeStatus;

    /// <summary>Runs as the unit initializes: something changing meanwhile.</summary>
    public Action? DuringInitialize;

    /// <summary>While set, a stop waits for it: Core Audio's daemon not answering.</summary>
    public ManualResetEventSlim? HoldStop;

    /// <summary>While set, a dispose waits for it.</summary>
    public ManualResetEventSlim? HoldDispose;

    private readonly List<string> _log = [];
    private readonly List<string?> _teardownThreads = [];

    /// <summary>The calls so far, as a copy: some come on other threads (teardown, latency reads).</summary>
    public List<string> Log
    {
        get
        {
            lock (_lock)
            {
                return [.. _log];
            }
        }
    }

    /// <summary>The thread each teardown call came on, as a copy.</summary>
    public List<string?> TeardownThreads
    {
        get
        {
            lock (_lock)
            {
                return [.. _teardownThreads];
            }
        }
    }

    public uint LastFlags { get; private set; }

    /// <summary>The render callback and its context as last registered, kept after the unit is gone: a callback
    /// Core Audio makes late.</summary>
    public (nint Proc, nint RefCon) Callback => (_render, _refCon);

    public int Listening
    {
        get
        {
            lock (_lock)
            {
                return _listeners.Count;
            }
        }
    }

    private void Say(string call)
    {
        lock (_lock)
        {
            _log.Add(call);
        }
    }

    public int NewDefaultOutput(out nint unit)
    {
        Say("New");
        unit = NewStatus == 0 ? _nextUnit++ : 0;
        return NewStatus;
    }

    public int CurrentDevice(nint unit, out uint device)
    {
        Say("CurrentDevice");
        device = Device;
        return 0;
    }

    public int NominalRate(uint device, out double rate)
    {
        Say("NominalRate");
        rate = Rate;
        return RateStatus;
    }

    public int FrameProperty(uint objectId, uint selector, uint scope, out uint frames)
    {
        frames = 0;
        if (objectId == StreamId)
        {
            Interlocked.Increment(ref StreamReads);
            frames = (uint)StreamLatency;
            return Interlocked.Decrement(ref FailStreamReads) >= 0 ? -1 : Ok(ref FailStreamReads);
        }

        switch (selector)
        {
            case CoreAudioNative.Latency:
                // One read of the device's latency, as the test counts them: it starts each whole read.
                Say("Latency");
                Interlocked.Exchange(ref HoldNextLatency, null)?.Wait();
                frames = (uint)Latency;
                var failed = Interlocked.Decrement(ref FailLatencyReads) >= 0;
                if (!failed)
                {
                    Ok(ref FailLatencyReads);
                }

                Interlocked.Increment(ref LatencyReads);
                return failed ? -1 : 0;
            case SafetyOffset:
            case BufferFrameSize:
                return 0;
            default:
                return -1;
        }
    }

    public int FirstOutputStream(uint device, out uint stream)
    {
        stream = HasStream ? StreamId : UnknownObject;
        return 0;
    }

    private static int Ok(ref int failures)
    {
        Interlocked.Exchange(ref failures, 0);
        return 0;
    }

    public int UnitLatency(nint unit, out double seconds)
    {
        seconds = UnitSeconds;
        return 0;
    }

    public string DeviceName(uint device)
    {
        Say("Name");
        return Name;
    }

    public int SetFormat(nint unit, int rate)
    {
        Say($"SetFormat {rate}");
        return 0;
    }

    public int SetRenderCallback(nint unit, delegate* unmanaged<nint, uint*, TimeStamp*, uint, uint, BufferList*, int> proc,
        nint refCon)
    {
        Say("SetRenderCallback");
        _render = (nint)proc;
        _refCon = refCon;
        _sampleTime = 0;
        return 0;
    }

    public int Initialize(nint unit)
    {
        Say("Initialize");
        DuringInitialize?.Invoke();
        return InitializeStatus;
    }

    public int Start(nint unit)
    {
        Say("Start");
        return StartStatus;
    }

    public int Stop(nint unit)
    {
        Teardown("Stop");
        HoldStop?.Wait();
        return 0;
    }

    public int Uninitialize(nint unit)
    {
        Teardown("Uninitialize");
        return 0;
    }

    public int Dispose(nint unit)
    {
        Teardown("Dispose");
        HoldDispose?.Wait();
        return DisposeStatus;
    }

    public int Listen(uint objectId, uint selector, uint scope,
        delegate* unmanaged<uint, uint, PropertyAddress*, nint, int> proc, nint clientData)
    {
        Say($"Listen {Code(selector)}");
        lock (_lock)
        {
            _listeners.Add((objectId, selector, scope, (nint)proc, clientData));
        }

        return 0;
    }

    public int Unlisten(uint objectId, uint selector, uint scope,
        delegate* unmanaged<uint, uint, PropertyAddress*, nint, int> proc, nint clientData)
    {
        Teardown($"Unlisten {Code(selector)}");
        lock (_lock)
        {
            _listeners.RemoveAll(l => l.Object == objectId && l.Selector == selector && l.Scope == scope
                                      && l.Data == clientData);
        }

        return 0;
    }

    private void Teardown(string call)
    {
        lock (_lock)
        {
            _log.Add(call);
            _teardownThreads.Add(Thread.CurrentThread.Name);
        }
    }

    /// <summary>Tells every listener for <paramref name="selector"/> that it changed, as Core Audio's notification thread
    /// would, passing <paramref name="alsoSaid"/> in the same call: properties it may report though they weren't
    /// listened for.</summary>
    public void Change(uint selector, params uint[] alsoSaid)
    {
        List<(uint Object, uint Selector, uint Scope, nint Proc, nint Data)> listeners;
        lock (_lock)
        {
            listeners = _listeners.FindAll(l => l.Selector == selector);
        }

        var addresses = stackalloc PropertyAddress[1 + alsoSaid.Length];
        addresses[0] = new PropertyAddress(selector, ObjectScopeGlobal);
        for (var i = 0; i < alsoSaid.Length; i++)
        {
            addresses[i + 1] = new PropertyAddress(alsoSaid[i], ObjectScopeGlobal);
        }

        foreach (var listener in listeners)
        {
            ((delegate* unmanaged<uint, uint, PropertyAddress*, nint, int>)listener.Proc)(listener.Object,
                (uint)(1 + alsoSaid.Length), addresses, listener.Data);
        }
    }

    /// <summary>Asks the callback for <paramref name="frames"/> into an interleaved stereo buffer of
    /// <paramref name="bufferFrames"/> (default: as many), with sample times running on unless
    /// <paramref name="skip"/> jumps them.</summary>
    public float[] Pull(int frames, int? bufferFrames = null, double skip = 0)
    {
        var size = bufferFrames ?? frames;
        // Guard samples past the buffer, which nothing may touch.
        var memory = new float[size * 2 + 8];
        Array.Fill(memory, 9f);
        fixed (float* samples = memory)
        {
            var list = new BufferList
            {
                NumberBuffers = 1,
                First = new AudioBuffer { NumberChannels = 2, DataByteSize = (uint)(size * 2 * sizeof(float)), Data = samples },
            };
            Call(frames, &list, skip);
        }

        for (var i = size * 2; i < memory.Length; i++)
        {
            Assert.Equal(9f, memory[i]);
        }

        return memory[..(size * 2)];
    }

    /// <summary>Asks the callback for <paramref name="frames"/> into two mono buffers, which it must not render into.</summary>
    public (float[] Left, float[] Right) PullPlanar(int frames)
    {
        var left = new float[frames];
        var right = new float[frames];
        Array.Fill(left, 9f);
        Array.Fill(right, 9f);
        var list = (BufferList*)NativeMemory.Alloc((nuint)(sizeof(BufferList) + sizeof(AudioBuffer)));
        try
        {
            fixed (float* l = left, r = right)
            {
                list->NumberBuffers = 2;
                var buffers = &list->First;
                buffers[0] = new AudioBuffer { NumberChannels = 1, DataByteSize = (uint)(frames * sizeof(float)), Data = l };
                buffers[1] = new AudioBuffer { NumberChannels = 1, DataByteSize = (uint)(frames * sizeof(float)), Data = r };
                Call(frames, list, 0);
            }
        }
        finally
        {
            NativeMemory.Free(list);
        }

        return (left, right);
    }

    private void Call(int frames, BufferList* list, double skip)
    {
        _sampleTime += skip;
        var time = new TimeStamp { SampleTime = _sampleTime, Flags = TimeStampSampleTimeValid };
        uint flags = 0;
        var render = (delegate* unmanaged<nint, uint*, TimeStamp*, uint, uint, BufferList*, int>)_render;
        Assert.Equal(0, render(_refCon, &flags, &time, 0, (uint)frames, list));
        _sampleTime += frames;
        LastFlags = flags;
    }

    private static string Code(uint selector) =>
        new([(char)(selector >> 24), (char)((selector >> 16) & 0xFF), (char)((selector >> 8) & 0xFF), (char)(selector & 0xFF)]);
}
