namespace ZGF.Gui;

/// <summary>A Windows GPU adapter's locally unique id (a <c>LUID</c>): the same adapter has the same one in every
/// process until the machine restarts, so two processes can agree on which GPU to use by it.</summary>
public readonly record struct GpuAdapterLuid(int HighPart, uint LowPart)
{
    /// <summary>The id packed as GL's <c>GL_DEVICE_LUID_EXT</c> and DXGI's <c>AdapterLuid</c> lay it out in memory:
    /// <see cref="LowPart"/> in the low 32 bits.</summary>
    public static GpuAdapterLuid FromPacked(ulong packed) => new((int)(uint)(packed >> 32), (uint)packed);
}
