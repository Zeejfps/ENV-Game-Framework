using ZGF.Desktop;
using ZGF.Desktop.Input;
using ZGF.Geometry;
using ZGF.KeyboardModule;

namespace ZGF.Gui.Tests;

/// <summary>
/// A scriptable <see cref="IWindow"/>: its size, framebuffer ratio, content scale and cursor are
/// settable, and the input events can be raised on demand — everything the scale and cursor paths
/// read from a window, with no OS behind it.
/// </summary>
internal sealed class FakeWindow : IWindow
{
    private double _cursorX, _cursorY;

    private readonly float _backingRatio;

    /// <param name="backingRatio">Framebuffer pixels per screen coordinate: 1 where the OS hands out
    /// window sizes in pixels (Windows, X11), 2 on a Retina panel.</param>
    /// <param name="contentScale">Defaults to <paramref name="backingRatio"/> — the Retina case, where
    /// the panel's extra pixels <em>are</em> the display setting. Pass the two apart for Windows,
    /// whose framebuffer stays window-sized at every scaling level.</param>
    public FakeWindow(int width = 1600, int height = 900, float backingRatio = 1f, float? contentScale = null)
    {
        _backingRatio = backingRatio;
        Width = width;
        Height = height;
        ContentScale = contentScale ?? backingRatio;
    }

    public int Width { get; private set; }
    public int Height { get; private set; }

    public int FramebufferWidth => (int)MathF.Round(Width * _backingRatio);
    public int FramebufferHeight => (int)MathF.Round(Height * _backingRatio);

    public float DpiScale => _backingRatio;

    public float ContentScale { get; private set; }
    public bool IsVisible { get; private set; } = true;
    public bool DrawsWhileHidden { get; set; }
    public bool ClosedImmediately { get; private set; }
    public bool IsFocused { get; set; } = true;
    public bool IsPointerOver { get; set; } = true;
    public bool IsMaximized { get; set; }
    public bool IsMinimized { get; set; }
    public int HiddenContentTop { get; set; }
    public bool MousePassThrough { get; private set; }
    public Action<PointI>? PointerCapture { get; private set; }
    public bool NeedsRedraw { get; private set; } = true;
    public bool InputEnabled { get; private set; } = true;
    public IWindow? Owner { get; private set; }
    public bool CloseCancelled { get; private set; }
    public bool IsDisposed { get; private set; }

    public int PositionX { get; private set; }
    public int PositionY { get; private set; }
    public int FrameLeft { get; set; }
    public int FrameTop { get; set; }
    public int FrameRight { get; set; }
    public int FrameBottom { get; set; }
    public MouseCursor Cursor { get; private set; } = MouseCursor.Default;

    // Declared to satisfy IWindow; a test raises only the ones it drives.
#pragma warning disable CS0067
    public event Action<int, int>? OnResize;
    public event Action<int, int>? OnFramebufferResize;
    public event Action<float>? OnContentScaleChanged;
    public event Action<int, int>? OnMove;
    public event Action<bool>? OnFocusChanged;
    public event Action<bool>? OnMinimizedChanged;
    public event Action? OnClose;
    public event Action<KeyboardKey, InputAction, KeyModifiers>? OnKey;
    public event Action<uint>? OnText;
    public event Action<PreeditText>? OnPreedit;
    public event Action<int, InputAction, KeyModifiers>? OnMouseButton;
    public event Action<double, double>? OnScroll;
    public event Action<double>? OnMagnify;
    public event Action<bool>? OnPointerEnter;
    public event Action<IReadOnlyList<string>>? OnFileDrop;
    public event Action? OnNonClientPress;
#pragma warning restore CS0067

    /// <summary>Moves the window onto a display of a different scale, the way the OS reports it on
    /// Windows: the content scale changes and nothing else does.</summary>
    public void RaiseContentScaleChanged(float contentScale)
    {
        ContentScale = contentScale;
        OnContentScaleChanged?.Invoke(contentScale);
    }

    public void SetCursorPosition(double x, double y)
    {
        _cursorX = x;
        _cursorY = y;
    }

    public void RaiseMouseButton(int button, InputAction action, KeyModifiers modifiers = KeyModifiers.None) =>
        OnMouseButton?.Invoke(button, action, modifiers);

    public void CancelClose() => CloseCancelled = true;
    public void RaiseClose() { CloseCancelled = false; OnClose?.Invoke(); }
    public void CloseImmediately() => ClosedImmediately = true;
    public void RaiseKey() => OnKey?.Invoke(KeyboardKey.A, InputAction.Press, KeyModifiers.None);
    public void RaiseText() => OnText?.Invoke('a');
    public void RaisePreedit() => OnPreedit?.Invoke(new PreeditText("a", 1, [], -1));
    public void RaiseScroll() => OnScroll?.Invoke(0, 1);
    public void SetInputEnabled(bool enabled) => InputEnabled = enabled;
    public void SetOwner(IWindow owner) => Owner = owner;

    public void SetTextInputFocus(bool focused) { }
    public void SetPreeditCursorRect(int x, int y, int width, int height) { }
    public void ResetPreedit() { }

    public string? Title { get; private set; }

    public void SetTitle(string title) => Title = title;

    public void Show() => IsVisible = true;
    public void Hide() => IsVisible = false;
    public void Focus() { IsFocused = true; OnFocusChanged?.Invoke(true); }
    public void Minimize()
    {
        IsMinimized = true;
        OnMinimizedChanged?.Invoke(true);
    }
    public void Maximize() => IsMaximized = true;

    public void Restore()
    {
        IsMaximized = false;
        if (!IsMinimized)
            return;
        IsMinimized = false;
        OnMinimizedChanged?.Invoke(false);
    }

    public bool IsFullscreen { get; private set; }

    public void EnterFullscreen() => IsFullscreen = true;

    /// <summary>Leaves fullscreen as the window itself does, as from macOS's green button, the host not asking.</summary>
    public void LeaveFullscreenByItself() => IsFullscreen = false;

    public void LeaveFullscreen(int screenX, int screenY, int widthPoints, int heightPoints)
    {
        if (!IsFullscreen) return;
        IsFullscreen = false;
        SetPosition(screenX, screenY);
        SetSize(widthPoints, heightPoints);
    }

    public void SetMousePassThrough(bool passThrough) => MousePassThrough = passThrough;
    public void CapturePointer(Action<PointI> onOutsideClick) => PointerCapture = onOutsideClick;
    public void ReleasePointerCapture() => PointerCapture = null;

    public void SetPosition(int screenX, int screenY)
    {
        PositionX = screenX;
        PositionY = screenY;
        OnMove?.Invoke(screenX, screenY);
    }

    public void SetSize(int widthPoints, int heightPoints)
    {
        Width = widthPoints;
        Height = heightPoints;
        OnResize?.Invoke(widthPoints, heightPoints);
        OnFramebufferResize?.Invoke(FramebufferWidth, FramebufferHeight);
    }

    public void GetPosition(out int screenX, out int screenY)
    {
        screenX = PositionX;
        screenY = PositionY;
    }

    public void GetFrameSize(out int left, out int top, out int right, out int bottom)
    {
        left = FrameLeft;
        top = FrameTop;
        right = FrameRight;
        bottom = FrameBottom;
    }

    public void GetCursorPosition(out double x, out double y)
    {
        x = _cursorX;
        y = _cursorY;
    }

    public void SetCursor(MouseCursor cursor) => Cursor = cursor;

    public bool PointerLocked { get; private set; }

    public void SetPointerLocked(bool locked) => PointerLocked = locked;
    public bool PointerHidden { get; private set; }
    public void SetPointerHidden(bool hidden) => PointerHidden = hidden;
    public void SetIcon(IReadOnlyList<WindowIconImage> icons) { }
    public void SetTitleBarTheme(bool dark) { }
    public bool CanExtendIntoTitleBar { get; set; }
    public TitleBarContent? TitleBar { get; private set; }
    public RectI CaptionButtons { get; set; }
    public CaptionButtonState CaptionButtonState { get; set; }

    /// <summary>How tall the title bar the content reaches under is, as Windows 11 has it: a shown window keeps its place
    /// as the content starts or stops reaching under it, so the content moves up and grows by this, or the other way.
    /// 0, the default, leaves the content where it is.</summary>
    public int TitleBarHeight { get; set; }

    public void ExtendIntoTitleBar(TitleBarContent? content)
    {
        var reached = TitleBar != null;
        TitleBar = content;
        if (IsFullscreen || reached == (content != null) || TitleBarHeight == 0) return;
        var by = content != null ? TitleBarHeight : -TitleBarHeight;
        PositionY -= by;
        Height += by;
    }
    public void RequestRedraw() => NeedsRedraw = true;

    public string GetClipboardText() => string.Empty;
    public void SetClipboardText(string text) { }

    public void Dispose() => IsDisposed = true;
}
