using ZGF.Geometry;

namespace ZGF.Desktop;

/// <summary>The window calls GLFW does not expose, for the platform the app runs on. Each is a no-op
/// where the platform has no counterpart.</summary>
internal class WindowPlatform
{
    public static readonly WindowPlatform Current = ForThisPlatform();

    private static WindowPlatform ForThisPlatform()
    {
        if (OperatingSystem.IsWindows())
            return new WindowsWindowPlatform();
        if (OperatingSystem.IsMacOS())
            return new MacOsWindowPlatform();
        if (OperatingSystem.IsLinux())
            return new LinuxWindowPlatform();
        return new WindowPlatform();
    }

    /// <summary>Keeps a popup out of the taskbar and the window cycle, and from taking activation.</summary>
    public virtual void DecoratePopup(IntPtr window) { }

    public virtual void CapturePointer(IntPtr window, Action<PointI> onOutsideClick) { }

    public virtual void ReleasePointerCapture(IntPtr window) { }

    public virtual void WatchNonClientPress(IntPtr window, Action onNonClientPress) { }

    public virtual void UnwatchNonClientPress(IntPtr window) { }

    /// <summary>Reports each trackpad pinch over the window's content: how much it magnifies, as the fraction to grow
    /// by (0.1 a tenth larger, negative smaller). GLFW passes pinches on nowhere; only macOS reports them here.</summary>
    public virtual void WatchMagnify(IntPtr window, Action<double> onMagnify) { }

    public virtual void UnwatchMagnify(IntPtr window) { }

    public virtual void SetTitleBarTheme(IntPtr window, bool dark) { }

    public virtual bool CanExtendIntoTitleBar => false;

    public virtual void ExtendIntoTitleBar(IntPtr window, TitleBarContent? content) { }

    public virtual RectI CaptionButtons(IntPtr window) => default;

    public virtual CaptionButtonState CaptionButtonState(IntPtr window) => Desktop.CaptionButtonState.None;

    /// <summary>How many pixels of the content, from its top, lie off the screen: where a maximized
    /// window's frame reaches past its monitor and the content starts at the frame's top.</summary>
    public virtual int HiddenContentTop(IntPtr window) => 0;

    /// <summary>How far the content reaches above where the window's frame, as GLFW computes it, puts
    /// it: the height of the title bar the content extends into, and 0 while it does not.</summary>
    public virtual int TitleBarOverlap(IntPtr window) => 0;

    public virtual void SetInputEnabled(IntPtr window, bool enabled) { }

    /// <summary>Whether the platform makes a window fullscreen its own way (<see cref="IsFullscreen"/>,
    /// <see cref="EnterFullscreen"/>, <see cref="LeaveFullscreen"/>) rather than by GLFW's monitor: on macOS, where GLFW's
    /// sets the display to the listed video mode nearest the one asked for, and the list holds none of the scaled modes a
    /// Retina display runs in, so the screen's resolution changed and the window was lost.</summary>
    public virtual bool HasOwnFullscreen => false;

    /// <summary>Whether <paramref name="window"/> is fullscreen the platform's own way, however it got there.</summary>
    public virtual bool IsFullscreen(IntPtr window) => false;

    /// <summary>Makes <paramref name="window"/> fullscreen the platform's own way.</summary>
    public virtual void EnterFullscreen(IntPtr window) { }

    /// <summary>Takes <paramref name="window"/> out of the platform's own fullscreen, the platform putting back the frame
    /// it had.</summary>
    public virtual void LeaveFullscreen(IntPtr window) { }

    /// <summary>After GLFW made <paramref name="window"/> fullscreen: lets other windows come over it where GLFW keeps
    /// it above them.</summary>
    public virtual void AfterEnterFullscreen(IntPtr window) { }

    public virtual void SetOwner(IntPtr window, IntPtr owner) { }
}
