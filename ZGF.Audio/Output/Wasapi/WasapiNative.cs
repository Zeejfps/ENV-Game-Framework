using System.Runtime.InteropServices;

namespace ZGF.Audio.Output.Wasapi;

/// <summary>WASAPI's types, the flat calls this output makes, and the vtable slots of the COM interfaces it calls through.
/// Every argument is blittable, so nothing is marshalled, and no COM interop of the runtime's is used (it needs code
/// generated at run time, which Native AOT doesn't have).</summary>
internal static unsafe class WasapiNative
{
    private const string Ole32 = "ole32.dll";
    private const string Kernel32 = "kernel32.dll";
    private const string Avrt = "avrt.dll";

    public static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    public static readonly Guid IidMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    public static readonly Guid IidAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    public static readonly Guid IidAudioRenderClient = new("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
    public static readonly Guid IidAudioClock = new("CD63314F-3FBA-4A1B-812C-EF96358728E7");
    public static readonly Guid IidUnknown = new("00000000-0000-0000-C000-000000000046");
    public static readonly Guid IidMMNotificationClient = new("7991EEC9-7E89-4D85-8390-6C703CEC60C0");
    public static readonly Guid PkeyDeviceFriendlyNameFormat = new("A45C254E-DF1C-4EFD-8020-67D146A850E0");
    public const uint PkeyDeviceFriendlyNameId = 14;

    public const int Ok = 0;
    public const int False = 1;
    public const int NoInterface = unchecked((int)0x80004002);
    public const int NotFound = unchecked((int)0x80070490);
    public const int DeviceInvalidated = unchecked((int)0x88890004);

    public const uint CoInitMultithreaded = 0;
    public const uint ClsctxAll = 0x17;
    public const uint StgmRead = 0;

    /// <summary><c>eRender</c> and <c>eConsole</c>: the default device for playing, as games and most apps use it.</summary>
    public const int FlowRender = 0;
    public const int RoleConsole = 0;

    public const int ShareModeShared = 0;
    public const uint StreamFlagsEventCallback = 0x00040000;
    public const uint StreamFlagsSrcDefaultQuality = 0x08000000;
    public const uint StreamFlagsAutoConvertPcm = 0x80000000;
    public const uint BufferFlagsSilent = 0x2;

    public const ushort WaveFormatIeeeFloat = 3;
    public const ushort VtLpwstr = 31;

    public const uint WaitObject0 = 0;
    public const uint WaitTimeout = 0x102;
    public const uint Infinite = 0xFFFFFFFF;

    /// <summary>A second in the 100 ns units WASAPI counts its durations and clock times in.</summary>
    public const long HundredNsPerSecond = 10_000_000;

    // IMMDeviceEnumerator, after IUnknown's three.
    public const int EnumeratorGetDefaultAudioEndpoint = 4;
    public const int EnumeratorRegisterEndpointNotificationCallback = 6;
    public const int EnumeratorUnregisterEndpointNotificationCallback = 7;

    // IMMDevice.
    public const int DeviceActivate = 3;
    public const int DeviceOpenPropertyStore = 4;

    // IPropertyStore.
    public const int PropertyStoreGetValue = 5;

    // IAudioClient.
    public const int ClientInitialize = 3;
    public const int ClientGetBufferSize = 4;
    public const int ClientGetStreamLatency = 5;
    public const int ClientGetCurrentPadding = 6;
    public const int ClientGetMixFormat = 8;
    public const int ClientGetDevicePeriod = 9;
    public const int ClientStart = 10;
    public const int ClientStop = 11;
    public const int ClientSetEventHandle = 13;
    public const int ClientGetService = 14;

    // IAudioRenderClient.
    public const int RenderGetBuffer = 3;
    public const int RenderReleaseBuffer = 4;

    // IAudioClock.
    public const int ClockGetFrequency = 3;
    public const int ClockGetPosition = 4;

    // IUnknown.
    public const int UnknownRelease = 2;

    /// <summary>A <c>WAVEFORMATEX</c>, packed as the SDK declares it.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct WaveFormat
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    /// <summary>A <c>PROPVARIANT</c>: its type, then a union whose largest member is two pointers.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct PropVariant
    {
        public ushort Type;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public nint Value;
        public nint Value2;
    }

    /// <summary>The function a COM object's vtable holds at <paramref name="slot"/>.</summary>
    public static nint Slot(nint self, int slot) => (*(nint**)self)[slot];

    [DllImport(Ole32)]
    public static extern int CoInitializeEx(void* reserved, uint coInit);

    [DllImport(Ole32)]
    public static extern void CoUninitialize();

    [DllImport(Ole32)]
    public static extern int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* instance);

    [DllImport(Ole32)]
    public static extern void CoTaskMemFree(void* memory);

    [DllImport(Ole32)]
    public static extern int PropVariantClear(PropVariant* value);

    [DllImport(Kernel32)]
    public static extern nint CreateEventW(void* attributes, int manualReset, int initialState, char* name);

    [DllImport(Kernel32)]
    public static extern int SetEvent(nint handle);

    [DllImport(Kernel32)]
    public static extern int CloseHandle(nint handle);

    [DllImport(Kernel32)]
    public static extern uint WaitForMultipleObjects(uint count, nint* handles, int waitAll, uint milliseconds);

    [DllImport(Avrt)]
    public static extern nint AvSetMmThreadCharacteristicsW(char* task, uint* taskIndex);

    [DllImport(Avrt)]
    public static extern int AvRevertMmThreadCharacteristics(nint handle);
}
