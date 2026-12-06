using ZGF.Desktop;
using ZGF.Gui.Immediate.Widgets;

namespace ZGF.Gui.Immediate.Tests;

/// <summary><see cref="Ui.PageByTriggers"/>: LT and RT glide a scroll a page, focus landing on what shows without the
/// scroll moving again to show it.</summary>
public sealed class TriggerPageTests
{
    private const float View = 300f;

    /// <summary>Tall enough that a page down (300 less the 48 overlap, 252) leaves stop 2 exactly at the view's top, inside
    /// the focus margin, where bringing it into view would have scrolled the page back up.</summary>
    private const float Stop = 126f;

    private const float Page = View - Ui.TriggerPageOverlap;

    private static UiFrames Frames()
    {
        var frames = new UiFrames(new DefaultUiState(), width: 400f, height: 400f, body: ui =>
        {
            ui.FocusScrollMargin = 24f;
            using var screen = ui.Screen();
            var scrollId = ui.GetId("list");
            var groupId = ui.GetId("stops");
            ui.PageByTriggers(scrollId, groupId, "Page up", "Page down");
            using (ui.Scroll(scrollId, new Box { Width = Sizing.Grow(), Height = View, Gap = 0f }))
            using (ui.FocusGroup(groupId, FocusOrder.Vertical))
            {
                for (var i = 0; i < 20; i++)
                {
                    var id = ui.GetId("stop-" + i);
                    ui.Pressable(id, enabled: true, out _, out _);
                    ui.Leaf(id, new Box { Width = 100f, Height = Stop });
                }
            }
        }) { FrameTime = 1f / 60f };
        frames.Frame();
        frames.Frame(ui => ui.Focus(ui.GetId("stop-0"), takesText: false));
        frames.Frame();
        return frames;
    }

    private static float Offset(UiFrames frames) => frames.Frame(ui => ui.ScrollOffset(ui.GetId("list")).Y);

    private static string? HintOf(UiFrames frames, GamepadButton button) =>
        frames.Frame(ui => ui.Hints.Where(h => h.Button == button).Select(h => h.Label).FirstOrDefault());

    [Fact]
    public void RT_glides_a_page_down_rather_than_jumping()
    {
        var frames = Frames();

        frames.TapGamepad(GamepadButton.RightTrigger).Frame(3);
        var under = Offset(frames);
        frames.Frame(60);

        Assert.InRange(under, 0.01f, Page - 0.01f);
        Assert.Equal(Page, Offset(frames));
    }

    [Fact]
    public void Focus_lands_on_the_first_stop_shown_whole_and_the_page_stays_where_it_glided_to()
    {
        var frames = Frames();

        frames.TapGamepad(GamepadButton.RightTrigger).Frame(60);

        Assert.True(frames.Frame(ui => ui.HasFocus(ui.GetId("stop-2"))));
        Assert.Equal(Page, Offset(frames));
        frames.Frame(30);
        Assert.Equal(Page, Offset(frames));
    }

    [Fact]
    public void A_press_while_it_glides_goes_on_from_where_it_was_going()
    {
        var frames = Frames();

        frames.TapGamepad(GamepadButton.RightTrigger).Frame(3);
        frames.TapGamepad(GamepadButton.RightTrigger).Frame(60);

        Assert.Equal(Page * 2f, Offset(frames));
    }

    [Fact]
    public void LT_glides_back_up_a_page()
    {
        var frames = Frames();
        frames.TapGamepad(GamepadButton.RightTrigger).Frame(60);
        frames.TapGamepad(GamepadButton.RightTrigger).Frame(60);

        frames.TapGamepad(GamepadButton.LeftTrigger).Frame(60);

        Assert.Equal(Page, Offset(frames));
    }

    [Fact]
    public void Each_trigger_is_hinted_while_the_scroll_can_go_its_way()
    {
        var frames = Frames();

        Assert.Null(HintOf(frames, GamepadButton.LeftTrigger));
        Assert.Equal("Page down", HintOf(frames, GamepadButton.RightTrigger));

        frames.TapGamepad(GamepadButton.RightTrigger).Frame(60);

        Assert.Equal("Page up", HintOf(frames, GamepadButton.LeftTrigger));
        Assert.Equal("Page down", HintOf(frames, GamepadButton.RightTrigger));
    }

    [Fact]
    public void A_pull_that_pages_nowhere_is_refused_and_one_that_pages_is_used()
    {
        var frames = Frames();
        var used = GamepadButtons.None;

        frames.PressGamepad(GamepadButton.LeftTrigger).Frame().Frame(ui => used = ui.GamepadUsedLastFrame);
        frames.ReleaseGamepad(GamepadButton.LeftTrigger).Frame();
        Assert.True(used.IsEmpty);

        frames.PressGamepad(GamepadButton.RightTrigger).Frame().Frame(ui => used = ui.GamepadUsedLastFrame);
        Assert.Equal(GamepadButtons.Of(GamepadButton.RightTrigger), used);
    }
}
