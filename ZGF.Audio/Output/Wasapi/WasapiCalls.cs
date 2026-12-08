using System.Runtime.Versioning;
using static ZGF.Audio.Output.Wasapi.WasapiNative;

namespace ZGF.Audio.Output.Wasapi;

/// <summary>What woke the output thread.</summary>
internal enum Woken
{
    /// <summary>The device wants more.</summary>
    Audio,

    /// <summary>The control thread asked it to stop.</summary>
    Stop,

    TimedOut,

    Failed,
}

/// <summary>What <see cref="WasapiOutput"/> asks of WASAPI, one call each, so its protocol (what it calls, in what
/// order, on which thread, and what it does with each answer) is tested against a fake. Each returns an HRESULT, 0 for
/// success. Every call but <see cref="Signal"/> is made on the output's own thread.</summary>
internal unsafe interface IWasapiCalls
{
    /// <summary>Joins the thread to the multithreaded apartment.</summary>
    int EnterThread();

    void LeaveThread();

    /// <summary>Asks the scheduler to treat the thread as audio; a handle to undo it, or 0 if it wouldn't.</summary>
    nint RaisePriority();

    void RestorePriority(nint handle);

    int NewEnumerator(out nint enumerator);

    int Listen(nint enumerator, nint listener);

    int Unlisten(nint enumerator, nint listener);

    /// <summary>The default device for playing; <see cref="WasapiNative.NotFound"/> if there is none.</summary>
    int DefaultDevice(nint enumerator, out nint device);

    /// <summary>The device's name, or "" if it has none to give.</summary>
    string DeviceName(nint device);

    int NewClient(nint device, out nint client);

    /// <summary>The rate of the format the device's mixer runs at.</summary>
    int MixRate(nint client, out uint rate);

    /// <summary>Shared and event driven, given float, packed, interleaved stereo at <paramref name="rate"/> Hz, which
    /// Windows converts to the device's channels.</summary>
    int Initialize(nint client, int rate);

    int BufferSize(nint client, out uint frames);

    int StreamLatency(nint client, out long hundredNs);

    int DevicePeriod(nint client, out long hundredNs);

    int SetEventHandle(nint client, nint signal);

    int RenderClient(nint client, out nint render);

    int Clock(nint client, out nint clock);

    int ClockFrequency(nint clock, out ulong perSecond);

    /// <summary>Where the device is in the stream, in the clock's units, and when it was there, in 100 ns.</summary>
    int ClockPosition(nint clock, out ulong position, out ulong hundredNs);

    int Start(nint client);

    int Stop(nint client);

    int Padding(nint client, out uint frames);

    int GetBuffer(nint render, uint frames, out float* samples);

    int ReleaseBuffer(nint render, uint frames, bool silent);

    void Release(nint unknown);

    /// <summary>A new event, or 0 if none could be made.</summary>
    nint NewEvent(bool manualReset);

    /// <summary>Sets the event. The only call made from another thread (the control thread's, to stop).</summary>
    void Signal(nint signal);

    void CloseEvent(nint signal);

    /// <summary>Waits for either event, <paramref name="stop"/> first if both are set.</summary>
    Woken Wait(nint audio, nint stop, uint milliseconds);
}

/// <summary>The calls, made.</summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class WasapiCalls : IWasapiCalls
{
    public int EnterThread() => CoInitializeEx(null, CoInitMultithreaded);

    public void LeaveThread() => CoUninitialize();

    public nint RaisePriority()
    {
        uint index = 0;
        fixed (char* task = "Pro Audio")
        {
            return AvSetMmThreadCharacteristicsW(task, &index);
        }
    }

    public void RestorePriority(nint handle) => AvRevertMmThreadCharacteristics(handle);

    public int NewEnumerator(out nint enumerator)
    {
        nint instance = 0;
        var clsid = ClsidMMDeviceEnumerator;
        var iid = IidMMDeviceEnumerator;
        var status = CoCreateInstance(&clsid, 0, ClsctxAll, &iid, &instance);
        enumerator = status == Ok ? instance : 0;
        return status;
    }

    public int Listen(nint enumerator, nint listener) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(enumerator, EnumeratorRegisterEndpointNotificationCallback))(
            enumerator, listener);

    public int Unlisten(nint enumerator, nint listener) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(enumerator, EnumeratorUnregisterEndpointNotificationCallback))(
            enumerator, listener);

    public int DefaultDevice(nint enumerator, out nint device)
    {
        nint found = 0;
        var status = ((delegate* unmanaged[Stdcall]<nint, int, int, nint*, int>)Slot(enumerator,
            EnumeratorGetDefaultAudioEndpoint))(enumerator, FlowRender, RoleConsole, &found);
        device = status == Ok ? found : 0;
        return status;
    }

    public string DeviceName(nint device)
    {
        nint store = 0;
        var open = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(device, DeviceOpenPropertyStore);
        if (open(device, StgmRead, &store) != Ok || store == 0)
        {
            return "";
        }

        try
        {
            var key = new PropertyKey { FormatId = PkeyDeviceFriendlyNameFormat, PropertyId = PkeyDeviceFriendlyNameId };
            var value = new PropVariant();
            var get = (delegate* unmanaged[Stdcall]<nint, PropertyKey*, PropVariant*, int>)Slot(store, PropertyStoreGetValue);
            if (get(store, &key, &value) != Ok)
            {
                return "";
            }

            try
            {
                return value.Type == VtLpwstr && value.Value != 0 ? new string((char*)value.Value) : "";
            }
            finally
            {
                PropVariantClear(&value);
            }
        }
        finally
        {
            Release(store);
        }
    }

    public int NewClient(nint device, out nint client)
    {
        nint instance = 0;
        var iid = IidAudioClient;
        var status = ((delegate* unmanaged[Stdcall]<nint, Guid*, uint, PropVariant*, nint*, int>)Slot(device,
            DeviceActivate))(device, &iid, ClsctxAll, null, &instance);
        client = status == Ok ? instance : 0;
        return status;
    }

    public int MixRate(nint client, out uint rate)
    {
        rate = 0;
        WaveFormat* format = null;
        var status = ((delegate* unmanaged[Stdcall]<nint, WaveFormat**, int>)Slot(client, ClientGetMixFormat))(client,
            &format);
        if (status == Ok && format != null)
        {
            rate = format->SamplesPerSec;
        }

        if (format != null)
        {
            CoTaskMemFree(format);
        }

        return status;
    }

    public int Initialize(nint client, int rate)
    {
        var format = new WaveFormat
        {
            FormatTag = WaveFormatIeeeFloat,
            Channels = 2,
            SamplesPerSec = (uint)rate,
            AvgBytesPerSec = (uint)rate * 8,
            BlockAlign = 8,
            BitsPerSample = 32,
            Size = 0,
        };
        const uint flags = StreamFlagsEventCallback | StreamFlagsAutoConvertPcm | StreamFlagsSrcDefaultQuality;
        return ((delegate* unmanaged[Stdcall]<nint, int, uint, long, long, WaveFormat*, Guid*, int>)Slot(client,
            ClientInitialize))(client, ShareModeShared, flags, 0, 0, &format, null);
    }

    public int BufferSize(nint client, out uint frames)
    {
        uint value = 0;
        var status = ((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(client, ClientGetBufferSize))(client, &value);
        frames = value;
        return status;
    }

    public int StreamLatency(nint client, out long hundredNs)
    {
        long value = 0;
        var status = ((delegate* unmanaged[Stdcall]<nint, long*, int>)Slot(client, ClientGetStreamLatency))(client, &value);
        hundredNs = value;
        return status;
    }

    public int DevicePeriod(nint client, out long hundredNs)
    {
        long shared = 0;
        long least = 0;
        var status = ((delegate* unmanaged[Stdcall]<nint, long*, long*, int>)Slot(client, ClientGetDevicePeriod))(client,
            &shared, &least);
        hundredNs = shared;
        return status;
    }

    public int SetEventHandle(nint client, nint signal) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(client, ClientSetEventHandle))(client, signal);

    public int RenderClient(nint client, out nint render) => Service(client, IidAudioRenderClient, out render);

    public int Clock(nint client, out nint clock) => Service(client, IidAudioClock, out clock);

    public int ClockFrequency(nint clock, out ulong perSecond)
    {
        ulong value = 0;
        var status = ((delegate* unmanaged[Stdcall]<nint, ulong*, int>)Slot(clock, ClockGetFrequency))(clock, &value);
        perSecond = value;
        return status;
    }

    public int ClockPosition(nint clock, out ulong position, out ulong hundredNs)
    {
        ulong at = 0;
        ulong when = 0;
        var status = ((delegate* unmanaged[Stdcall]<nint, ulong*, ulong*, int>)Slot(clock, ClockGetPosition))(clock, &at,
            &when);
        position = at;
        hundredNs = when;
        return status;
    }

    public int Start(nint client) => ((delegate* unmanaged[Stdcall]<nint, int>)Slot(client, ClientStart))(client);

    public int Stop(nint client) => ((delegate* unmanaged[Stdcall]<nint, int>)Slot(client, ClientStop))(client);

    public int Padding(nint client, out uint frames)
    {
        uint value = 0;
        var status = ((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(client, ClientGetCurrentPadding))(client,
            &value);
        frames = value;
        return status;
    }

    public int GetBuffer(nint render, uint frames, out float* samples)
    {
        byte* data = null;
        var status = ((delegate* unmanaged[Stdcall]<nint, uint, byte**, int>)Slot(render, RenderGetBuffer))(render, frames,
            &data);
        samples = status == Ok ? (float*)data : null;
        return status;
    }

    public int ReleaseBuffer(nint render, uint frames, bool silent) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)Slot(render, RenderReleaseBuffer))(render, frames,
            silent ? BufferFlagsSilent : 0);

    public void Release(nint unknown) =>
        ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(unknown, UnknownRelease))(unknown);

    public nint NewEvent(bool manualReset) => CreateEventW(null, manualReset ? 1 : 0, 0, null);

    public void Signal(nint signal) => SetEvent(signal);

    public void CloseEvent(nint signal) => CloseHandle(signal);

    public Woken Wait(nint audio, nint stop, uint milliseconds)
    {
        var handles = stackalloc nint[2];
        handles[0] = stop;
        handles[1] = audio;
        return WaitForMultipleObjects(2, handles, 0, milliseconds) switch
        {
            WaitObject0 => Woken.Stop,
            WaitObject0 + 1 => Woken.Audio,
            WaitTimeout => Woken.TimedOut,
            _ => Woken.Failed,
        };
    }

    private static int Service(nint client, Guid iid, out nint service)
    {
        nint instance = 0;
        var status = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(client, ClientGetService))(client, &iid,
            &instance);
        service = status == Ok ? instance : 0;
        return status;
    }
}
