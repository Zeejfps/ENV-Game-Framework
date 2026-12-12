namespace ZGF.Gui.Tests;

public sealed class GpuAdapterLuidTests
{
    [Fact]
    public void FromPackedPutsTheLowWordInLowPart()
    {
        var luid = GpuAdapterLuid.FromPacked(0x0000_0001_0001_4DE2);

        Assert.Equal(new GpuAdapterLuid(1, 0x14DE2), luid);
    }

    [Fact]
    public void FromPackedKeepsTheHighWordsSign()
    {
        var luid = GpuAdapterLuid.FromPacked(0xFFFF_FFFF_8000_0000);

        Assert.Equal(new GpuAdapterLuid(-1, 0x8000_0000), luid);
    }
}
