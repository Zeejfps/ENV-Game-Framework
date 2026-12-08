using ZGF.Geometry;
using ZGF.Gui.Testing.Gpu;

namespace ZGF.Gui.Tests;

/// <summary>
/// A corner radius larger than the rect, as a pill's 999 is, rounds its ends fully, as CSS does; the
/// shaders alone drew nothing for it.
/// </summary>
[Collection(GpuCollection.Name)]
public sealed class PillRadiusTests(GpuDeviceFixture fixture)
{
    private const int CanvasWidth = 200;
    private const int CanvasHeight = 60;
    private const uint Red = 0xFFFF0000u;

    private RgbaImage Render(float radius)
    {
        using var session = fixture.Device.CreateSession(CanvasWidth, CanvasHeight, 1f);
        session.Draw(canvas => canvas.DrawRect(new DrawRectInputs
        {
            Position = new RectF(20f, 20f, 120f, 20f),
            Style = new RectStyle { BackgroundColor = Red, BorderRadius = BorderRadiusStyle.All(radius) },
            ZIndex = 0,
        }));
        return session.Read();
    }

    private static bool IsRed(Rgba8 pixel) => pixel == new Rgba8(0xFF, 0x00, 0x00, 0xFF);

    [GpuTheory]
    [InlineData(10f)]
    [InlineData(999f)]
    public void Rect_RadiusOfHalfItsHeightOrMore_IsAPill(float radius)
    {
        var image = Render(radius);

        // The middle is filled, and the very corner is cut away.
        Assert.True(IsRed(image[80, CanvasHeight - 30]));
        Assert.False(IsRed(image[20, CanvasHeight - 21]));
    }

    [GpuFact]
    public void Rect_PillRadius_DrawsAsTheExactPill()
    {
        var pill = Render(10f);
        var huge = Render(999f);

        for (var y = 0; y < CanvasHeight; y++)
        {
            for (var x = 0; x < CanvasWidth; x++)
            {
                Assert.Equal(pill[x, y], huge[x, y]);
            }
        }
    }
}
