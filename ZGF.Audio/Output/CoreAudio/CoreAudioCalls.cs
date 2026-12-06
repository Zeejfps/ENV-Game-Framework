using static ZGF.Audio.Output.CoreAudio.CoreAudioNative;

namespace ZGF.Audio.Output.CoreAudio;

/// <summary>What <see cref="CoreAudioOutput"/> asks of Core Audio, one call each, so its protocol (what it calls, in
/// what order, on which thread, and what it does with each answer) is tested against a fake. Each returns Core Audio's
/// status, 0 for success.</summary>
internal unsafe interface ICoreAudioCalls
{
    /// <summary>A new instance of the default output unit, which follows the system's default device.</summary>
    int NewDefaultOutput(out nint unit);

    /// <summary>The device the unit plays to now; <see cref="CoreAudioNative.UnknownObject"/> if none.</summary>
    int CurrentDevice(nint unit, out uint device);

    int NominalRate(uint device, out double rate);

    /// <summary>A property counted in frames (a device's latency, safety offset or buffer size; a stream's
    /// latency).</summary>
    int FrameProperty(uint objectId, uint selector, uint scope, out uint frames);

    /// <summary>The device's first output stream; <see cref="CoreAudioNative.UnknownObject"/>, and success, if it has
    /// none.</summary>
    int FirstOutputStream(uint device, out uint stream);

    /// <summary>The unit's own latency (its converter's), in seconds.</summary>
    int UnitLatency(nint unit, out double seconds);

    /// <summary>The device's name, or "" if it has none to give.</summary>
    string DeviceName(uint device);

    /// <summary>Sets what the unit is given: float, packed, interleaved stereo at <paramref name="rate"/> Hz.</summary>
    int SetFormat(nint unit, int rate);

    int SetRenderCallback(nint unit, delegate* unmanaged<nint, uint*, TimeStamp*, uint, uint, BufferList*, int> proc,
        nint refCon);

    int Initialize(nint unit);

    int Start(nint unit);

    int Stop(nint unit);

    int Uninitialize(nint unit);

    int Dispose(nint unit);

    int Listen(uint objectId, uint selector, uint scope,
        delegate* unmanaged<uint, uint, PropertyAddress*, nint, int> proc, nint clientData);

    int Unlisten(uint objectId, uint selector, uint scope,
        delegate* unmanaged<uint, uint, PropertyAddress*, nint, int> proc, nint clientData);
}

/// <summary>The calls, made.</summary>
internal sealed unsafe class CoreAudioCalls : ICoreAudioCalls
{
    public int NewDefaultOutput(out nint unit)
    {
        unit = 0;
        var description = new ComponentDescription
        {
            Type = TypeOutput,
            SubType = SubTypeDefaultOutput,
            Manufacturer = ManufacturerApple,
        };
        var component = AudioComponentFindNext(0, &description);
        if (component == 0)
        {
            // Not a Core Audio status: there is no such component.
            return -1;
        }

        nint instance;
        var status = AudioComponentInstanceNew(component, &instance);
        unit = status == 0 ? instance : 0;
        return status;
    }

    public int CurrentDevice(nint unit, out uint device)
    {
        uint id = UnknownObject;
        var size = (uint)sizeof(uint);
        var status = AudioUnitGetProperty(unit, PropertyCurrentDevice, ScopeGlobal, 0, &id, &size);
        device = id;
        return status;
    }

    public int NominalRate(uint device, out double rate)
    {
        double value = 0;
        var status = Get(device, NominalSampleRate, ObjectScopeGlobal, &value, sizeof(double));
        rate = value;
        return status;
    }

    public int FrameProperty(uint objectId, uint selector, uint scope, out uint frames)
    {
        uint value = 0;
        var status = Get(objectId, selector, scope, &value, sizeof(uint));
        frames = value;
        return status;
    }

    public int FirstOutputStream(uint device, out uint stream)
    {
        stream = UnknownObject;
        var address = new PropertyAddress(Streams, ObjectScopeOutput);
        uint size = 0;
        var status = AudioObjectGetPropertyDataSize(device, &address, 0, null, &size);
        if (status != 0 || size < sizeof(uint))
        {
            // No streams is an answer, not a failure.
            return status;
        }

        var ids = stackalloc uint[(int)Math.Min(size / sizeof(uint), 64)];
        var room = (uint)(Math.Min(size / sizeof(uint), 64) * sizeof(uint));
        status = AudioObjectGetPropertyData(device, &address, 0, null, &room, ids);
        if (status == 0 && room >= sizeof(uint))
        {
            stream = ids[0];
        }

        return status;
    }

    public int UnitLatency(nint unit, out double seconds)
    {
        double value = 0;
        var size = (uint)sizeof(double);
        var status = AudioUnitGetProperty(unit, PropertyLatency, ScopeGlobal, 0, &value, &size);
        seconds = value;
        return status;
    }

    public string DeviceName(uint device)
    {
        nint text = 0;
        if (Get(device, ObjectName, ObjectScopeGlobal, &text, (uint)sizeof(nint)) != 0 || text == 0)
        {
            return "";
        }

        try
        {
            var length = (int)Math.Min(256, CFStringGetLength(text));
            var chars = stackalloc char[length];
            CFStringGetCharacters(text, new CfRange { Location = 0, Length = length }, chars);
            return new string(chars, 0, length);
        }
        finally
        {
            CFRelease(text);
        }
    }

    public int SetFormat(nint unit, int rate)
    {
        var format = new StreamDescription
        {
            SampleRate = rate,
            FormatId = FormatLinearPcm,
            FormatFlags = FormatFlagIsFloat | FormatFlagIsPacked,
            BytesPerPacket = 8,
            FramesPerPacket = 1,
            BytesPerFrame = 8,
            ChannelsPerFrame = 2,
            BitsPerChannel = 32,
        };
        return AudioUnitSetProperty(unit, PropertyStreamFormat, ScopeInput, 0, &format, (uint)sizeof(StreamDescription));
    }

    public int SetRenderCallback(nint unit,
        delegate* unmanaged<nint, uint*, TimeStamp*, uint, uint, BufferList*, int> proc, nint refCon)
    {
        var callback = new RenderCallbackStruct { Proc = proc, RefCon = refCon };
        return AudioUnitSetProperty(unit, PropertySetRenderCallback, ScopeInput, 0, &callback,
            (uint)sizeof(RenderCallbackStruct));
    }

    public int Initialize(nint unit) => AudioUnitInitialize(unit);

    public int Start(nint unit) => AudioOutputUnitStart(unit);

    public int Stop(nint unit) => AudioOutputUnitStop(unit);

    public int Uninitialize(nint unit) => AudioUnitUninitialize(unit);

    public int Dispose(nint unit) => AudioComponentInstanceDispose(unit);

    public int Listen(uint objectId, uint selector, uint scope,
        delegate* unmanaged<uint, uint, PropertyAddress*, nint, int> proc, nint clientData)
    {
        var address = new PropertyAddress(selector, scope);
        return AudioObjectAddPropertyListener(objectId, &address, proc, clientData);
    }

    public int Unlisten(uint objectId, uint selector, uint scope,
        delegate* unmanaged<uint, uint, PropertyAddress*, nint, int> proc, nint clientData)
    {
        var address = new PropertyAddress(selector, scope);
        return AudioObjectRemovePropertyListener(objectId, &address, proc, clientData);
    }

    private static int Get(uint objectId, uint selector, uint scope, void* data, uint size)
    {
        var address = new PropertyAddress(selector, scope);
        return AudioObjectGetPropertyData(objectId, &address, 0, null, &size, data);
    }
}
