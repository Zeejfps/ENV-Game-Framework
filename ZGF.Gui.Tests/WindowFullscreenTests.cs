using ZGF.Desktop;

namespace ZGF.Gui.Tests;

public sealed class WindowFullscreenTests
{
    private static readonly TitleBarContent TitleBar = new(0xFF101010u, [], [], static _ => true);

    [Fact]
    public void Leaving_puts_back_the_bounds_with_the_title_bar_reached_under_again()
    {
        var window = new FakeWindow(1200, 800) { CanExtendIntoTitleBar = true, TitleBarHeight = 32 };
        window.SetPosition(100, 120);
        window.ExtendIntoTitleBar(TitleBar);
        window.SetPosition(100, 120);
        window.SetSize(1200, 800);
        var fullscreen = new WindowFullscreen();

        fullscreen.Enter(window, 100, 120, 1200, 800, TitleBar);
        Assert.True(window.IsFullscreen);
        Assert.Null(window.TitleBar);
        Assert.False(fullscreen.MaximizedBefore);

        var restored = fullscreen.Leave(window);

        Assert.Same(TitleBar, restored);
        Assert.Same(TitleBar, window.TitleBar);
        Assert.False(window.IsFullscreen);
        Assert.False(fullscreen.IsFullscreen);
        window.GetPosition(out var x, out var y);
        Assert.Equal((100, 120, 1200, 800), (x, y, window.Width, window.Height));
    }

    [Fact]
    public void A_window_maximized_before_is_maximized_again()
    {
        var window = new FakeWindow { IsMaximized = true };
        var fullscreen = new WindowFullscreen();

        fullscreen.Enter(window, 10, 20, 900, 600, titleBar: null);
        Assert.True(fullscreen.MaximizedBefore);
        window.IsMaximized = false;

        Assert.Null(fullscreen.Leave(window));
        Assert.True(window.IsMaximized);
        Assert.Null(fullscreen.MaximizedBefore);
    }

    [Fact]
    public void A_fullscreen_the_window_left_by_itself_is_forgotten_and_not_entered_again_by_leaving()
    {
        var window = new FakeWindow();
        var fullscreen = new WindowFullscreen();
        fullscreen.Enter(window, 10, 20, 900, 600, titleBar: null);
        Assert.False(fullscreen.Follow(window));
        Assert.True(fullscreen.IsFullscreen);

        window.LeaveFullscreenByItself();

        Assert.True(fullscreen.Follow(window));
        Assert.False(fullscreen.IsFullscreen);
        Assert.Null(fullscreen.MaximizedBefore);
        fullscreen.Leave(window);
        Assert.False(window.IsFullscreen);
    }

    [Fact]
    public void Bounds_are_not_to_be_kept_until_leaving_is_done()
    {
        var window = new FakeWindow { CanExtendIntoTitleBar = true, TitleBarHeight = 32 };
        var fullscreen = new WindowFullscreen();
        var keptWhileLeaving = new List<bool>();
        fullscreen.Enter(window, 0, 0, 800, 600, TitleBar);
        window.OnMove += (_, _) => keptWhileLeaving.Add(fullscreen.IsFullscreen);

        fullscreen.Leave(window);

        Assert.NotEmpty(keptWhileLeaving);
        Assert.All(keptWhileLeaving, Assert.True);
    }
}
