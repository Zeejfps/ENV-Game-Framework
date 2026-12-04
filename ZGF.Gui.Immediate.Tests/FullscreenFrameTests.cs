using ZGF.Desktop;
using ZGF.KeyboardModule;
using ZGF.Gui.Immediate.Testing;

namespace ZGF.Gui.Immediate.Tests;

public sealed class FullscreenFrameTests
{
    [Fact]
    public void A_frame_asks_for_fullscreen_and_while_it_is_there_is_no_title_bar_to_draw()
    {
        var frames = new UiFrames(new DefaultUiState(), body: static _ => { }) { CanDrawTitleBar = true };
        frames.Frame(ui => ui.EnterFullscreen());
        Assert.True(frames.RequestedFullscreen);

        frames.IsFullscreen = true;
        Assert.Equal((true, false), frames.Frame(ui => (ui.IsFullscreen, ui.CanDrawTitleBar)));
        Assert.Null(frames.RequestedFullscreen);

        frames.Frame(ui => ui.LeaveFullscreen());
        Assert.False(frames.RequestedFullscreen);
    }
}

public sealed class KeyRepeatFrameTests
{
    [Fact]
    public void A_key_held_repeats_as_strokes_marked_repeats()
    {
        var frames = new UiFrames(new DefaultUiState(), body: static _ => { });

        frames.RepeatKey(KeyboardKey.F11);

        Assert.Equal([new KeyStroke(KeyboardKey.F11, true, KeyModifiers.None)], frames.Frame(ui => ui.Input.Keys.AsSpan().ToArray()));
    }
}
