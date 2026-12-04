namespace ZGF.Gui.Immediate;

/// <summary>How the window is shown: at its normal size and place, minimized, or maximized.</summary>
public enum WindowState
{
    Normal,
    Minimized,
    Maximized,
}

public abstract partial class Ui
{
    /// <summary>The state this frame asked the window for, taken once it is drawn; null when it asked
    /// for none.</summary>
    internal WindowState? RequestedWindowState { get; private set; }

    /// <summary>Minimizes the window once this frame is drawn.</summary>
    public void MinimizeWindow() => RequestedWindowState = WindowState.Minimized;

    /// <summary>Maximizes the window once this frame is drawn.</summary>
    public void MaximizeWindow() => RequestedWindowState = WindowState.Maximized;

    /// <summary>Brings the window back to its normal size and place once this frame is drawn.</summary>
    public void RestoreWindow() => RequestedWindowState = WindowState.Normal;

    /// <summary>Whether the main window covers its monitor, borderless (<see cref="EnterFullscreen"/>), as of this frame.
    /// While it does, <see cref="CanDrawTitleBar"/> is false, as it has no title bar.</summary>
    public bool IsFullscreen { get; internal set; }

    /// <summary>Whether this frame asked for the window to be fullscreen (true) or back in its frame (false); null when
    /// it asked neither.</summary>
    internal bool? RequestedFullscreen { get; private set; }

    /// <summary>Makes the main window cover the monitor it is on, borderless, once this frame is drawn: not maximized,
    /// which keeps its frame. <see cref="LeaveFullscreen"/> puts it back as it was, maximized or at its bounds, which
    /// <see cref="WindowBounds"/> keeps telling meanwhile. See <c>IWindow.EnterFullscreen</c> for how each platform
    /// does it.</summary>
    public void EnterFullscreen() => RequestedFullscreen = true;

    /// <summary>Puts a fullscreen window back as it was before <see cref="EnterFullscreen"/>, once this frame is drawn.</summary>
    public void LeaveFullscreen() => RequestedFullscreen = false;

    /// <summary>Whether this frame asked for the window to come to the front.</summary>
    internal bool IsFrontRequested { get; private set; }

    /// <summary>Brings the window to the front once this frame is drawn: shown again when it is
    /// minimized, as it was before, and given the focus, as far as the platform lets an app take it.</summary>
    public void BringWindowToFront() => IsFrontRequested = true;

    private void BeginWindowState()
    {
        RequestedWindowState = null;
        RequestedFullscreen = null;
        IsFrontRequested = false;
    }
}
