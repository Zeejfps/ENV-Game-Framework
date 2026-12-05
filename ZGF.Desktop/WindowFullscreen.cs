namespace ZGF.Desktop;

/// <summary>
/// A window made fullscreen and put back as it was: its bounds, whether it was maximized, and the title bar its content
/// reached under. Its content reaches under no title bar while fullscreen, and on leaving the title bar is reached under
/// again before the bounds are put back: reached under after them, it would move the content up and grow it by the title
/// bar's height, and those bounds would be kept as the window's.
/// </summary>
public sealed class WindowFullscreen
{
    private sealed record Before(int X, int Y, int Width, int Height, bool Maximized, TitleBarContent? TitleBar);

    private Before? _before;

    /// <summary>Whether the window is fullscreen by <see cref="Enter"/>, until <see cref="Leave"/> has put it back.
    /// Bounds a window reports meanwhile are not its own, so nothing should keep them.</summary>
    public bool IsFullscreen => _before != null;

    /// <summary>Whether the window was maximized before it was made fullscreen; null while it is not.</summary>
    public bool? MaximizedBefore => _before?.Maximized;

    /// <summary>Makes <paramref name="window"/> fullscreen, to be put back at <paramref name="x"/>, <paramref name="y"/>,
    /// <paramref name="width"/>, <paramref name="height"/> (its bounds when not maximized), maximized if it is now, its
    /// content reaching under <paramref name="titleBar"/> again. Nothing when already fullscreen or when the window could
    /// not be made so.</summary>
    public void Enter(IWindow window, int x, int y, int width, int height, TitleBarContent? titleBar)
    {
        if (_before != null) return;
        var maximized = window.IsMaximized;
        if (titleBar != null)
            window.ExtendIntoTitleBar(null);
        window.EnterFullscreen();
        if (!window.IsFullscreen)
        {
            if (titleBar != null)
                window.ExtendIntoTitleBar(titleBar);
            return;
        }
        _before = new Before(x, y, width, height, maximized, titleBar);
    }

    /// <summary>Forgets a fullscreen <paramref name="window"/> has left by itself, as macOS's own is left from the green
    /// button or the View menu, which puts the window back as it was; true when it did. Call it before each frame, so
    /// the window is not thought fullscreen, nor taken into fullscreen again by the next <see cref="Leave"/>.</summary>
    public bool Follow(IWindow window)
    {
        if (_before == null || window.IsFullscreen) return false;
        _before = null;
        return true;
    }

    /// <summary>Puts <paramref name="window"/> back as it was before <see cref="Enter"/>; the title bar its content reaches
    /// under again, or null for none. <see cref="IsFullscreen"/> stays true until it is all done.</summary>
    public TitleBarContent? Leave(IWindow window)
    {
        var before = _before;
        if (before == null) return null;
        window.LeaveFullscreen(before.X, before.Y, before.Width, before.Height);
        if (before.TitleBar != null)
        {
            window.ExtendIntoTitleBar(before.TitleBar);
            window.SetPosition(before.X, before.Y);
            window.SetSize(before.Width, before.Height);
        }
        if (before.Maximized)
            window.Maximize();
        _before = null;
        return before.TitleBar;
    }
}
