using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static ZGF.Audio.Output.Wasapi.WasapiNative;

namespace ZGF.Audio.Output.Wasapi;

/// <summary>An <c>IMMNotificationClient</c> built by hand, as the runtime's COM interop needs code generated at run time:
/// native memory holding its vtable, answering <c>IUnknown</c> and <c>IMMNotificationClient</c> only, its count of
/// references kept with <see cref="Interlocked"/> and the memory freed when it reaches zero. The one who made it holds
/// one reference from <see cref="Create"/> until after unregistering it, since registering holds none. Its callbacks
/// only mark the output lost when the default device for playing changes, and return at once.</summary>
internal static unsafe class EndpointListener
{
    [StructLayout(LayoutKind.Sequential)]
    private struct VTable
    {
        public nint QueryInterface;
        public nint AddRef;
        public nint Release;
        public nint OnDeviceStateChanged;
        public nint OnDeviceAdded;
        public nint OnDeviceRemoved;
        public nint OnDefaultDeviceChanged;
        public nint OnPropertyValueChanged;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Listener
    {
        public VTable* Vtbl;
        public int* Lost;
        public int References;
        public VTable Table;
    }

    /// <summary>A listener that sets <paramref name="lost"/> to 1, holding one reference for its maker.
    /// <paramref name="lost"/> must outlive every callback, so the caller never frees it.</summary>
    public static nint Create(int* lost)
    {
        var listener = (Listener*)NativeMemory.AllocZeroed((nuint)sizeof(Listener));
        listener->Table = new VTable
        {
            QueryInterface = (nint)(delegate* unmanaged[Stdcall]<Listener*, Guid*, void**, int>)&QueryInterfaceSlot,
            AddRef = (nint)(delegate* unmanaged[Stdcall]<Listener*, uint>)&AddRefSlot,
            Release = (nint)(delegate* unmanaged[Stdcall]<Listener*, uint>)&ReleaseSlot,
            OnDeviceStateChanged = (nint)(delegate* unmanaged[Stdcall]<Listener*, char*, uint, int>)&OnDeviceStateChanged,
            OnDeviceAdded = (nint)(delegate* unmanaged[Stdcall]<Listener*, char*, int>)&OnDeviceAdded,
            OnDeviceRemoved = (nint)(delegate* unmanaged[Stdcall]<Listener*, char*, int>)&OnDeviceRemoved,
            OnDefaultDeviceChanged = (nint)(delegate* unmanaged[Stdcall]<Listener*, int, int, char*, int>)&OnDefaultDeviceChanged,
            OnPropertyValueChanged = (nint)(delegate* unmanaged[Stdcall]<Listener*, char*, PropertyKey, int>)&OnPropertyValueChanged,
        };
        listener->Vtbl = &listener->Table;
        listener->Lost = lost;
        listener->References = 1;
        return (nint)listener;
    }

    /// <summary>Lets go of the maker's reference; the count left.</summary>
    public static uint Unhold(nint listener) => Release((Listener*)listener);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int QueryInterfaceSlot(Listener* self, Guid* iid, void** found)
    {
        if (found == null)
        {
            return unchecked((int)0x80004003); // E_POINTER
        }

        if (iid != null && (*iid == IidUnknown || *iid == IidMMNotificationClient))
        {
            Interlocked.Increment(ref self->References);
            *found = self;
            return Ok;
        }

        *found = null;
        return NoInterface;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint AddRefSlot(Listener* self) => (uint)Interlocked.Increment(ref self->References);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint ReleaseSlot(Listener* self) => Release(self);

    private static uint Release(Listener* self)
    {
        var left = Interlocked.Decrement(ref self->References);
        if (left == 0)
        {
            NativeMemory.Free(self);
        }

        return (uint)Math.Max(0, left);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OnDeviceStateChanged(Listener* self, char* id, uint state) => Ok;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OnDeviceAdded(Listener* self, char* id) => Ok;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OnDeviceRemoved(Listener* self, char* id) => Ok;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OnDefaultDeviceChanged(Listener* self, int flow, int role, char* id)
    {
        if (flow == FlowRender && role == RoleConsole)
        {
            Interlocked.Exchange(ref *self->Lost, 1);
        }

        return Ok;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OnPropertyValueChanged(Listener* self, char* id, PropertyKey key) => Ok;
}
