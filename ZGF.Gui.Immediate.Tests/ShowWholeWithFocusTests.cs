using ZGF.Desktop;
using ZGF.Gui.Immediate.Widgets;

namespace ZGF.Gui.Immediate.Tests;

/// <summary>An element that <see cref="Ui.ShowWholeWithFocus"/> comes into view whole as focus moves into it, as a shelf's
/// title with its cards does.</summary>
public sealed class ShowWholeWithFocusTests
{
    private const float Title = 40f;
    private const float Stop = 60f;

    private static UiFrames Frames(bool whole) => new(new DefaultUiState(), width: 400f, height: 400f, body: ui =>
    {
        ui.FocusScrollMargin = 10f;
        using var screen = ui.Screen();
        using (ui.Scroll("list", new Box { Width = Sizing.Grow(), Height = 300f, Gap = 0f }))
        {
            for (var i = 0; i < 10; i++)
            {
                using (ui.Column(new Box { Width = Sizing.Grow(), Gap = 0f }))
                {
                    if (whole)
                        ui.ShowWholeWithFocus();
                    ui.Leaf(ui.GetId("title-" + i), new Box { Width = Sizing.Grow(), Height = Title });
                    var id = ui.GetId("stop-" + i);
                    ui.Pressable(id, enabled: true, out _, out _);
                    ui.Leaf(id, new Box { Width = 100f, Height = Stop });
                }
            }
        }
    });

    private static UiFrames ScrolledToBottomFocused(bool whole)
    {
        var frames = Frames(whole);
        frames.Frame();
        frames.Frame(ui => ui.Focus(ui.GetId("stop-0"), takesText: false));
        for (var i = 0; i < 9; i++)
            frames.TapGamepad(GamepadButton.DpadDown).Frame(30);
        return frames;
    }

    [Fact]
    public void Focus_moved_up_shows_the_rows_title_over_its_stop()
    {
        var frames = ScrolledToBottomFocused(whole: true);
        for (var i = 0; i < 4; i++)
            frames.TapGamepad(GamepadButton.DpadUp).Frame(30);

        Assert.True(frames.Frame(ui => ui.HasFocus(ui.GetId("stop-5"))));
        var title = frames.RectOf("title-5");
        var view = frames.RectOf("list");
        Assert.Equal(view.Y + 10f, title.Y, 1f);
    }

    [Fact]
    public void Without_it_focus_moved_up_shows_the_stop_alone()
    {
        var frames = ScrolledToBottomFocused(whole: false);
        for (var i = 0; i < 4; i++)
            frames.TapGamepad(GamepadButton.DpadUp).Frame(30);

        var stop = frames.RectOf("stop-5");
        var view = frames.RectOf("list");
        Assert.Equal(view.Y + 10f, stop.Y, 1f);
    }

    [Fact]
    public void Focus_moved_down_still_shows_the_stop_at_the_bottom()
    {
        var frames = Frames(whole: true);
        frames.Frame();
        frames.Frame(ui => ui.Focus(ui.GetId("stop-0"), takesText: false));
        for (var i = 0; i < 6; i++)
            frames.TapGamepad(GamepadButton.DpadDown).Frame(30);
        var stop = frames.RectOf("stop-6");
        var view = frames.RectOf("list");
        Assert.Equal(view.Bottom - 10f, stop.Bottom, 1f);
    }
}
