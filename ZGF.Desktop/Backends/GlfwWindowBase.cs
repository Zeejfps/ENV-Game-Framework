using System.Runtime.InteropServices;
using GLFW;
using Monitor = GLFW.Monitor;
using ZGF.Desktop.Input;
using ZGF.Geometry;
using ZGF.KeyboardModule;
using ZGF.KeyboardModule.GlfwAdapter;

namespace ZGF.Desktop.Backends;

// Shared GLFW-backed IWindow plumbing: event wiring, IME, and every backend-agnostic
// property/method. Backends (OpenGL, Metal) subclass this and fill only the seams that
// differ — native handle, DPI computation, present step, and drawable-size upkeep.
public abstract class GlfwWindowBase : IWindow
{
    private readonly GlfwImeBridge? _ime;
    private readonly SizeCallback _windowSizeCallback;
    private readonly SizeCallback _framebufferSizeCallback;
    private readonly WindowContentsScaleCallback _contentScaleCallback;
    private readonly PositionCallback _windowPosCallback;
    private readonly FocusCallback _focusCallback;
    private readonly IconifyCallback _iconifyCallback;
    private readonly WindowCallback _closeCallback;
    private readonly WindowCallback _refreshCallback;
    private readonly KeyCallback _keyCallback;
    private readonly CharCallback _charCallback;
    private readonly MouseButtonCallback _mouseButtonCallback;
    private readonly MouseCallback _scrollCallback;
    private readonly MouseEnterCallback _cursorEnterCallback;
    private readonly FileDropCallback _dropCallback;

    private int _width;
    private int _height;
    private int _framebufferWidth;
    private int _framebufferHeight;
    private bool _isVisible;
    private bool _isDisposed;
    private MouseCursor _currentCursor = MouseCursor.Default;
    private float _currentCursorScale;
    private bool _pointerLocked;
    private bool _pointerHidden;
    private Action? _nonClientPress;
    private Action<double>? _magnify;

    protected float DpiScaleValue = 1f;
    protected float ContentScaleValue = 1f;

    public Window GlfwWindow { get; }
    public bool IsMain { get; }

    public Action? RenderFrame { get; set; }
    public event Action? OnClosed;

    // A headless window, never shown and given input by automation, gets no IME bridge, so it never touches the OS input method.
    protected GlfwWindowBase(Window window, bool isMain, bool headless)
    {
        GlfwWindow = window;
        IsMain = isMain;
        GLFW.Glfw.GetWindowSize(window, out _width, out _height);
        GLFW.Glfw.GetFramebufferSize(window, out _framebufferWidth, out _framebufferHeight);
        _isVisible = isMain && GLFW.Glfw.GetWindowAttribute(window, WindowAttribute.Visible);

        _windowSizeCallback = HandleWindowSizeChanged;
        _framebufferSizeCallback = HandleFramebufferSizeChanged;
        _contentScaleCallback = HandleContentScaleChanged;
        _windowPosCallback = HandleWindowPositionChanged;
        _focusCallback = HandleFocusChanged;
        _iconifyCallback = HandleIconified;
        _closeCallback = HandleClose;
        // OS damage event (expose, restore from minimize) — rendering is gated on NeedsRedraw.
        _refreshCallback = _ => NeedsRedraw = true;
        _keyCallback = HandleKey;
        _charCallback = HandleChar;
        _mouseButtonCallback = HandleMouseButton;
        _scrollCallback = HandleScroll;
        _cursorEnterCallback = HandleCursorEnter;
        _dropCallback = HandleFileDrop;
        GLFW.Glfw.SetWindowSizeCallback(window, _windowSizeCallback);
        GLFW.Glfw.SetFramebufferSizeCallback(window, _framebufferSizeCallback);
        GLFW.Glfw.SetWindowContentScaleCallback(window, _contentScaleCallback);
        GLFW.Glfw.SetWindowPositionCallback(window, _windowPosCallback);
        GLFW.Glfw.SetWindowFocusCallback(window, _focusCallback);
        GLFW.Glfw.SetWindowIconifyCallback(window, _iconifyCallback);
        GLFW.Glfw.SetCloseCallback(window, _closeCallback);
        GLFW.Glfw.SetWindowRefreshCallback(window, _refreshCallback);
        GLFW.Glfw.SetKeyCallback(window, _keyCallback);
        GLFW.Glfw.SetCharCallback(window, _charCallback);
        GLFW.Glfw.SetMouseButtonCallback(window, _mouseButtonCallback);
        GLFW.Glfw.SetScrollCallback(window, _scrollCallback);
        GLFW.Glfw.SetCursorEnterCallback(window, _cursorEnterCallback);
        GLFW.Glfw.SetDropCallback(window, _dropCallback);

        if (headless)
            return;
        _ime = new GlfwImeBridge(window);
        _ime.OnPreedit += preedit => OnPreedit?.Invoke(preedit);
    }

    // The OS-native window handle (Win32 HWND / Cocoa NSWindow / X11 Window), for the platform
    // calls GLFW does not expose.
    internal abstract IntPtr NativeHandle { get; }

    private static WindowPlatform Platform => WindowPlatform.Current;

    public int Width => _width;
    public int Height => _height;
    public int FramebufferWidth => _framebufferWidth;
    public int FramebufferHeight => _framebufferHeight;
    public float DpiScale => DpiScaleValue;
    public float ContentScale => ContentScaleValue;
    public bool IsVisible => _isVisible;

    public bool DrawsWhileHidden { get; set; }
    public bool IsFocused => GLFW.Glfw.GetWindowAttribute(GlfwWindow, WindowAttribute.Focused);
    public bool IsPointerOver => GLFW.Glfw.GetWindowAttribute(GlfwWindow, WindowAttribute.MouseHover);
    public bool NeedsRedraw { get; private set; } = true;
    public bool IsMaximized => GLFW.Glfw.GetWindowAttribute(GlfwWindow, WindowAttribute.Maximized);
    public bool IsMinimized => GLFW.Glfw.GetWindowAttribute(GlfwWindow, WindowAttribute.Iconified);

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
    public event Action<bool>? OnPointerEnter;
    public event Action<IReadOnlyList<string>>? OnFileDrop;

    public event Action<double>? OnMagnify
    {
        add
        {
            if (_magnify == null)
                Platform.WatchMagnify(NativeHandle, RaiseMagnify);
            _magnify += value;
        }
        remove
        {
            _magnify -= value;
            if (_magnify == null)
                Platform.UnwatchMagnify(NativeHandle);
        }
    }

    private void RaiseMagnify(double magnification) => _magnify?.Invoke(magnification);

    public event Action? OnNonClientPress
    {
        add
        {
            if (_nonClientPress == null)
                Platform.WatchNonClientPress(NativeHandle, RaiseNonClientPress);
            _nonClientPress += value;
        }
        remove
        {
            _nonClientPress -= value;
            if (_nonClientPress == null)
                Platform.UnwatchNonClientPress(NativeHandle);
        }
    }

    private void RaiseNonClientPress() => _nonClientPress?.Invoke();

    public void SetTextInputFocus(bool focused) => _ime?.SetTextInputFocus(focused);

    public void SetPreeditCursorRect(int x, int y, int width, int height) =>
        _ime?.SetCursorRectangle(x, y, width, height);

    public void ResetPreedit() => _ime?.Reset();

    public void SetTitle(string title) => GLFW.Glfw.SetWindowTitle(GlfwWindow, title);

    public void Show()
    {
        GLFW.Glfw.ShowWindow(GlfwWindow);
        _isVisible = true;
        DrawsWhileHidden = false;
        NeedsRedraw = true;
    }

    public void Hide()
    {
        GLFW.Glfw.HideWindow(GlfwWindow);
        _isVisible = false;
    }

    public void Focus() => GLFW.Glfw.FocusWindow(GlfwWindow);

    public void Minimize() => GLFW.Glfw.IconifyWindow(GlfwWindow);

    public void Maximize() => GLFW.Glfw.MaximizeWindow(GlfwWindow);

    public void Restore() => GLFW.Glfw.RestoreWindow(GlfwWindow);

    public bool IsFullscreen => Platform.HasOwnFullscreen
        ? Platform.IsFullscreen(NativeHandle)
        : GLFW.Glfw.GetWindowMonitor(GlfwWindow) != Monitor.None;

    public void EnterFullscreen()
    {
        if (IsFullscreen) return;
        NeedsRedraw = true;
        if (Platform.HasOwnFullscreen)
        {
            Platform.EnterFullscreen(NativeHandle);
            return;
        }
        var monitor = MonitorHoldingMiddle();
        if (monitor == Monitor.None) return;
        var mode = GLFW.Glfw.GetVideoMode(monitor);
        GLFW.Glfw.SetWindowAttribute(GlfwWindow, WindowAttribute.AutoIconify, false);
        GLFW.Glfw.SetWindowMonitor(GlfwWindow, monitor, 0, 0, mode.Width, mode.Height, mode.RefreshRate);
        Platform.AfterEnterFullscreen(NativeHandle);
    }

    public void LeaveFullscreen(int screenX, int screenY, int widthPoints, int heightPoints)
    {
        if (!IsFullscreen) return;
        NeedsRedraw = true;
        if (Platform.HasOwnFullscreen)
        {
            // The platform puts back the frame the window had, which is the one given.
            Platform.LeaveFullscreen(NativeHandle);
            return;
        }
        GLFW.Glfw.SetWindowMonitor(GlfwWindow, Monitor.None, screenX, screenY, widthPoints, heightPoints, 0);
        // GLFW places the window by its frame's styles; a content reaching under the title bar is put back where it was
        // the way SetPosition and SetSize put it.
        SetPosition(screenX, screenY);
        SetSize(widthPoints, heightPoints);
    }

    /// <summary>The monitor holding the window's middle, else the nearest to it, else the primary one; none when no
    /// monitor is connected.</summary>
    private Monitor MonitorHoldingMiddle()
    {
        GLFW.Glfw.GetWindowPosition(GlfwWindow, out var x, out var y);
        var middleX = x + _width / 2;
        var middleY = y + _height / 2;
        var best = Monitor.None;
        var bestDistance = long.MaxValue;
        foreach (var monitor in GLFW.Glfw.Monitors)
        {
            GLFW.Glfw.GetMonitorPosition(monitor, out var left, out var top);
            var mode = GLFW.Glfw.GetVideoMode(monitor);
            var dx = middleX < left ? left - middleX : middleX >= left + mode.Width ? middleX - (left + mode.Width - 1) : 0;
            var dy = middleY < top ? top - middleY : middleY >= top + mode.Height ? middleY - (top + mode.Height - 1) : 0;
            var distance = (long)dx * dx + (long)dy * dy;
            if (distance >= bestDistance) continue;
            best = monitor;
            bestDistance = distance;
        }
        return best == Monitor.None ? GLFW.Glfw.PrimaryMonitor : best;
    }

    // GLFW places and sizes the window by the frame its styles describe, title bar included, so while
    // the content reaches under the title bar each call is offset by the title bar's height.
    public void SetPosition(int screenX, int screenY)
    {
        var overlap = Platform.TitleBarOverlap(NativeHandle);
        GLFW.Glfw.SetWindowPosition(GlfwWindow, screenX, screenY + overlap);
    }

    public void SetSize(int widthPoints, int heightPoints)
    {
        var overlap = Platform.TitleBarOverlap(NativeHandle);
        GLFW.Glfw.SetWindowSize(GlfwWindow, widthPoints, heightPoints - overlap);
    }

    public void GetPosition(out int screenX, out int screenY) =>
        GLFW.Glfw.GetWindowPosition(GlfwWindow, out screenX, out screenY);

    public void GetFrameSize(out int left, out int top, out int right, out int bottom)
    {
        GLFW.Glfw.GetWindowFrameSize(GlfwWindow, out left, out top, out right, out bottom);
        top -= Platform.TitleBarOverlap(NativeHandle);
    }

    public void SetMousePassThrough(bool passThrough) =>
        GLFW.Glfw.SetWindowAttribute(GlfwWindow, WindowAttribute.MousePassthrough, passThrough);

    public void CapturePointer(Action<PointI> onOutsideClick) => Platform.CapturePointer(NativeHandle, onOutsideClick);

    public void ReleasePointerCapture() => Platform.ReleasePointerCapture(NativeHandle);

    public void SetInputEnabled(bool enabled) => Platform.SetInputEnabled(NativeHandle, enabled);

    public void SetOwner(IWindow owner)
    {
        if (owner is GlfwWindowBase native)
            Platform.SetOwner(NativeHandle, native.NativeHandle);
    }

    public void GetCursorPosition(out double x, out double y) =>
        GLFW.Glfw.GetCursorPosition(GlfwWindow, out x, out y);

    public void SetCursor(MouseCursor cursor)
    {
        // A shape ZGF draws is sized by the content scale, so moving to a screen of another scale draws it anew.
        if (cursor == _currentCursor && ContentScaleValue == _currentCursorScale) return;
        _currentCursor = cursor;
        _currentCursorScale = ContentScaleValue;
        GLFW.Glfw.SetCursor(GlfwWindow, GlfwCursors.Get(cursor, ContentScaleValue));
    }

    public void SetPointerLocked(bool locked)
    {
        _pointerLocked = locked;
        ApplyCursorMode();
        if (GLFW.Glfw.RawMouseMotionSupported())
            GLFW.Glfw.SetInputMode(GlfwWindow, InputMode.RawMouseMotion, locked ? 1 : 0);
    }

    public void SetPointerHidden(bool hidden)
    {
        if (hidden == _pointerHidden) return;
        _pointerHidden = hidden;
        ApplyCursorMode();
    }

    /// <summary>A lock disables the pointer, hiding it too; otherwise it is hidden while asked, else as normal.</summary>
    private void ApplyCursorMode()
    {
        var mode = _pointerLocked ? CursorMode.Disabled : _pointerHidden ? CursorMode.Hidden : CursorMode.Normal;
        GLFW.Glfw.SetInputMode(GlfwWindow, InputMode.Cursor, (int)mode);
    }

    public void SetTitleBarTheme(bool dark) => Platform.SetTitleBarTheme(NativeHandle, dark);

    public bool CanExtendIntoTitleBar => Platform.CanExtendIntoTitleBar;

    public void ExtendIntoTitleBar(TitleBarContent? content) => Platform.ExtendIntoTitleBar(NativeHandle, content);

    public RectI CaptionButtons => Platform.CaptionButtons(NativeHandle);
    public CaptionButtonState CaptionButtonState => Platform.CaptionButtonState(NativeHandle);
    public int HiddenContentTop => Platform.HiddenContentTop(NativeHandle);

    public void SetIcon(IReadOnlyList<WindowIconImage> icons)
    {
        // macOS windows have no icon of their own, and GLFW reports an error for trying; the Dock
        // shows the app bundle's.
        if (OperatingSystem.IsMacOS())
            return;
        var images = new Image[icons.Count];
        var handles = new GCHandle[icons.Count];
        try
        {
            for (var i = 0; i < icons.Count; i++)
            {
                handles[i] = GCHandle.Alloc(icons[i].Pixels, GCHandleType.Pinned);
                images[i] = new Image(icons[i].Width, icons[i].Height, handles[i].AddrOfPinnedObject());
            }
            GLFW.Glfw.SetWindowIcon(GlfwWindow, images.Length, images);
        }
        finally
        {
            foreach (var h in handles)
                if (h.IsAllocated) h.Free();
        }
    }

    public void RequestRedraw() => NeedsRedraw = true;

    public string GetClipboardText() => GLFW.Glfw.GetClipboardString(GlfwWindow);
    public void SetClipboardText(string text) => GLFW.Glfw.SetClipboardString(GlfwWindow, text);

    public virtual void MakeContextCurrent() { }

    public void RenderNow()
    {
        // Cleared before drawing so a redraw requested mid-frame survives to the next iteration.
        NeedsRedraw = false;
        RenderFrame?.Invoke();
        Present();
    }

    // The backend's per-frame present step (buffer swap for OpenGL; nothing for Metal, which
    // presents its drawable inside RenderFrame).
    protected abstract void Present();

    // Current DPI scale, recomputed on framebuffer changes. Subclasses must set DpiScaleValue in
    // their constructor once their backend-specific state is ready, then this keeps it in sync.
    protected abstract float ComputeDpiScale();

    // The OS content scale for the monitor this window is on, recomputed when the platform reports it
    // changed. Subclasses must set ContentScaleValue in their constructor, as with DpiScaleValue.
    protected virtual float ComputeContentScale()
    {
        // X and Y can differ in principle; one number has to come out, and taking X matches what
        // every desktop actually ships.
        GLFW.Glfw.GetWindowContentScale(GlfwWindow, out var xScale, out _);
        return xScale > 0f ? xScale : 1f;
    }

    // Hooks for backends whose swapchain/layer must track the window/framebuffer size.
    protected virtual void OnWindowResized(int width, int height) { }
    protected virtual void OnFramebufferResized(int width, int height) { }

    private void HandleWindowSizeChanged(Window window, int width, int height)
    {
        _width = width;
        _height = height;
        // Read here as well as in the framebuffer callback: GLFW does not order the two, and the
        // canvas takes its whole size from the framebuffer, so a handler that runs first must not see
        // the previous one.
        GLFW.Glfw.GetFramebufferSize(window, out _framebufferWidth, out _framebufferHeight);
        OnWindowResized(width, height);
        OnResize?.Invoke(width, height);
    }

    private void HandleFramebufferSizeChanged(Window window, int width, int height)
    {
        _framebufferWidth = width;
        _framebufferHeight = height;
        OnFramebufferResized(width, height);
        DpiScaleValue = ComputeDpiScale();
        OnFramebufferResize?.Invoke(width, height);
    }

    private void HandleContentScaleChanged(Window window, float xScale, float yScale)
    {
        ContentScaleValue = ComputeContentScale();
        OnContentScaleChanged?.Invoke(ContentScaleValue);
    }

    private void HandleWindowPositionChanged(Window window, int x, int y) => OnMove?.Invoke(x, y);

    private void HandleFocusChanged(Window window, bool focused) => OnFocusChanged?.Invoke(focused);

    private void HandleIconified(IntPtr window, bool iconified) => OnMinimizedChanged?.Invoke(iconified);

    private void HandleClose(Window window) => OnClose?.Invoke();

    public void CancelClose() => GLFW.Glfw.SetWindowShouldClose(GlfwWindow, false);

    public void CloseImmediately() => GLFW.Glfw.SetWindowShouldClose(GlfwWindow, true);

    private void HandleKey(Window window, Keys key, int scanCode, InputState state, ModifierKeys mods) =>
        OnKey?.Invoke(key.Adapt(), (InputAction)state, (KeyModifiers)mods);

    // GLFW hands us the code point the OS committed, with layout, modifiers and dead keys already
    // applied, and it filters control codes — so this fires for 'й' and 'é' but not for Ctrl/Cmd+C.
    private void HandleChar(Window window, uint codePoint) => OnText?.Invoke(codePoint);

    private void HandleMouseButton(Window window, MouseButton button, InputState state, ModifierKeys mods) =>
        OnMouseButton?.Invoke((int)button, (InputAction)state, (KeyModifiers)mods);

    private void HandleScroll(Window window, double x, double y) => OnScroll?.Invoke(x, y);

    private void HandleCursorEnter(Window window, bool entering) => OnPointerEnter?.Invoke(entering);

    // GLFW hands over an array of UTF-8 path strings it frees once the callback returns.
    private void HandleFileDrop(Window window, int count, IntPtr paths)
    {
        var dropped = new string[count];
        for (var i = 0; i < count; i++)
        {
            var path = Marshal.ReadIntPtr(paths, i * IntPtr.Size);
            dropped[i] = Marshal.PtrToStringUTF8(path) ?? "";
        }
        OnFileDrop?.Invoke(dropped);
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        if (_nonClientPress != null)
            Platform.UnwatchNonClientPress(NativeHandle);
        if (_magnify != null)
            Platform.UnwatchMagnify(NativeHandle);
        if (!IsMain)
        {
            GLFW.Glfw.DestroyWindow(GlfwWindow);
            OnClosed?.Invoke();
        }
    }
}
