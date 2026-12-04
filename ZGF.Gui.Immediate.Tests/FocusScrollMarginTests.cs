using ZGF.Desktop;
using ZGF.Gui.Immediate.Widgets;

namespace ZGF.Gui.Immediate.Tests;

/// <summary>Focus moved into a scroll is brought into view <see cref="Ui.FocusScrollMargin"/> from its edge.</summary>
public sealed class FocusScrollMarginTests
{
    private const float Row = 50f;
    private const float View = 300f;

    private static UiFrames Frames(float margin) => new(new DefaultUiState(), width: 400f, height: 400f, body: ui =>
    {
        ui.FocusScrollMargin = margin;
        using var screen = ui.Screen();
        using (ui.Scroll("list", new Box { Width = Sizing.Grow(), Height = View, Gap = 0f }))
        {
            for (var i = 0; i < 20; i++)
            {
                var id = ui.GetId("row-" + i);
                ui.Pressable(id, enabled: true, out _, out _);
                ui.Leaf(id, new Box { Width = Sizing.Grow(), Height = Row });
            }
        }
    });

    [Theory]
    [InlineData(20f)]
    [InlineData(40f)]
    public void Focus_moved_down_past_the_view_stops_the_margin_short_of_its_end(float margin)
    {
        var frames = Frames(margin);
        frames.Frame();
        frames.Frame(ui => ui.Focus(ui.GetId("row-0"), takesText: false));
        for (var i = 0; i < 8; i++)
            frames.TapGamepad(GamepadButton.DpadDown).Frame(30);

        var row = frames.RectOf("row-8");
        var view = frames.RectOf("list");
        Assert.Equal(view.Bottom - margin, row.Bottom, 1f);
    }

    [Fact]
    public void Focus_put_onto_a_stop_out_of_sight_shows_it_and_scrolls_it_into_view()
    {
        var frames = Frames(20f);
        frames.Frame();
        frames.Frame(ui => ui.FocusOnto(ui.GetId("row-15")));
        frames.Frame(30);

        Assert.True(frames.Frame(ui => ui.HasFocus(ui.GetId("row-15")) && ui.FocusVisible));
        var row = frames.RectOf("row-15");
        var view = frames.RectOf("list");
        Assert.Equal(view.Bottom - 20f, row.Bottom, 1f);
    }
}
