using System.Runtime.InteropServices;

namespace ZGF.Audio.Output.CoreAudio;

/// <summary>Core Audio's types and the calls this output makes, by their paths in /System/Library/Frameworks. Every
/// argument is blittable, so nothing is marshalled.</summary>
internal static unsafe class CoreAudioNative
{
    private const string AudioToolbox = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    private const string CoreAudioLib = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    public const uint TypeOutput = 0x61756f75; // 'auou'
    public const uint SubTypeDefaultOutput = 0x64656620; // 'def '
    public const uint ManufacturerApple = 0x6170706c; // 'appl'

    public const uint PropertyStreamFormat = 8;
    public const uint PropertyLatency = 12;
    public const uint PropertySetRenderCallback = 23;
    public const uint PropertyCurrentDevice = 2000;
    public const uint ScopeGlobal = 0;
    public const uint ScopeInput = 1;

    public const uint FormatLinearPcm = 0x6c70636d; // 'lpcm'
    public const uint FormatFlagIsFloat = 1;
    public const uint FormatFlagIsPacked = 8;

    public const uint RenderActionOutputIsSilence = 16;
    public const uint TimeStampSampleTimeValid = 1;

    public const uint SystemObject = 1;
    public const uint UnknownObject = 0;
    public const uint ElementMain = 0;
    public const uint ObjectScopeGlobal = 0x676c6f62; // 'glob'
    public const uint ObjectScopeOutput = 0x6f757470; // 'outp'
    public const uint DefaultOutputDevice = 0x644f7574; // 'dOut'
    public const uint NominalSampleRate = 0x6e737274; // 'nsrt'
    public const uint DeviceIsAlive = 0x6c69766e; // 'livn'
    public const uint BufferFrameSize = 0x6673697a; // 'fsiz'
    public const uint Latency = 0x6c746e63; // 'ltnc'
    public const uint SafetyOffset = 0x73616674; // 'saft'
    public const uint Streams = 0x73746d23; // 'stm#'
    public const uint ObjectName = 0x6c6e616d; // 'lnam'
    public const uint ProcessorOverload = 0x6f766572; // 'over'

    [StructLayout(LayoutKind.Sequential)]
    public struct ComponentDescription
    {
        public uint Type;
        public uint SubType;
        public uint Manufacturer;
        public uint Flags;
        public uint FlagsMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct StreamDescription
    {
        public double SampleRate;
        public uint FormatId;
        public uint FormatFlags;
        public uint BytesPerPacket;
        public uint FramesPerPacket;
        public uint BytesPerFrame;
        public uint ChannelsPerFrame;
        public uint BitsPerChannel;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RenderCallbackStruct
    {
        public delegate* unmanaged<nint, uint*, TimeStamp*, uint, uint, BufferList*, int> Proc;
        public nint RefCon;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TimeStamp
    {
        public double SampleTime;
        public ulong HostTime;
        public double RateScalar;
        public ulong WordClockTime;
        public fixed byte Smpte[24];
        public uint Flags;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AudioBuffer
    {
        public uint NumberChannels;
        public uint DataByteSize;
        public void* Data;
    }

    /// <summary>An <c>AudioBufferList</c>: its count, then that many buffers from <see cref="First"/> on.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BufferList
    {
        public uint NumberBuffers;
        public AudioBuffer First;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PropertyAddress(uint selector, uint scope)
    {
        public uint Selector = selector;
        public uint Scope = scope;
        public uint Element = ElementMain;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CfRange
    {
        public nint Location;
        public nint Length;
    }

    [DllImport(AudioToolbox)]
    public static extern nint AudioComponentFindNext(nint component, ComponentDescription* description);

    [DllImport(AudioToolbox)]
    public static extern int AudioComponentInstanceNew(nint component, nint* instance);

    [DllImport(AudioToolbox)]
    public static extern int AudioComponentInstanceDispose(nint instance);

    [DllImport(AudioToolbox)]
    public static extern int AudioUnitSetProperty(nint unit, uint id, uint scope, uint element, void* data, uint size);

    [DllImport(AudioToolbox)]
    public static extern int AudioUnitGetProperty(nint unit, uint id, uint scope, uint element, void* data, uint* size);

    [DllImport(AudioToolbox)]
    public static extern int AudioUnitInitialize(nint unit);

    [DllImport(AudioToolbox)]
    public static extern int AudioUnitUninitialize(nint unit);

    [DllImport(AudioToolbox)]
    public static extern int AudioOutputUnitStart(nint unit);

    [DllImport(AudioToolbox)]
    public static extern int AudioOutputUnitStop(nint unit);

    [DllImport(CoreAudioLib)]
    public static extern int AudioObjectGetPropertyData(uint objectId, PropertyAddress* address, uint qualifierSize,
        void* qualifier, uint* size, void* data);

    [DllImport(CoreAudioLib)]
    public static extern int AudioObjectGetPropertyDataSize(uint objectId, PropertyAddress* address, uint qualifierSize,
        void* qualifier, uint* size);

    [DllImport(CoreAudioLib)]
    public static extern int AudioObjectAddPropertyListener(uint objectId, PropertyAddress* address,
        delegate* unmanaged<uint, uint, PropertyAddress*, nint, int> listener, nint clientData);

    [DllImport(CoreAudioLib)]
    public static extern int AudioObjectRemovePropertyListener(uint objectId, PropertyAddress* address,
        delegate* unmanaged<uint, uint, PropertyAddress*, nint, int> listener, nint clientData);

    [DllImport(CoreFoundation)]
    public static extern nint CFStringGetLength(nint text);

    [DllImport(CoreFoundation)]
    public static extern void CFStringGetCharacters(nint text, CfRange range, char* buffer);

    [DllImport(CoreFoundation)]
    public static extern void CFRelease(nint value);
}
