using ZGF.Desktop;
using ZGF.Desktop.Input;
using ZGF.Geometry;
using ZGF.KeyboardModule;

namespace ZGF.Gui.Immediate.Widgets;

/// <summary>
/// A web page that <see cref="UiWidgets.WebView"/> shows and forwards input to. The app opens it, keeps it
/// for as long as it shows it, and disposes it after; the page keeps running in frames that do not show
/// it. Its frames arrive between the UI's, each asking for a frame of the UI to show it.
/// </summary>
public sealed class WebPage : IDisposable
{
    private readonly Ui _ui;
    private readonly HashSet<KeyboardKey> _heldKeys = new();
    private int _widthPx;
    private int _heightPx;
    /// <summary>The device pixels a CSS pixel of the page takes, as it renders, and the UI's units one takes, as it is
    /// shown.</summary>
    private float _ratio;
    private float _scale = 1f;
    private bool _focused;
    private bool _pointerInside;
    private PointF _pointer = new(float.NaN, float.NaN);
    private bool _rightDown;
    private bool _middleDown;
    private bool _disposed;

    /// <summary>The size of the latest frame, in pixels, width in the high half and height in the low; 0 while it is
    /// not known. Written as frames arrive, read as the page is drawn.</summary>
    private long _frameSizePx;

    private WebPage(Ui ui, IWebViewFactory factory, WebViewSetup setup)
    {
        _ui = ui;
        ImageId = "webpage:" + Guid.NewGuid().ToString("N");
        PopupImageId = ImageId + ":popup";
        View = factory.Create(new FrameSink(this), setup);
        Background = setup.Background | 0xFF000000;
        View.CursorChanged += cursor => Cursor = CursorOf(cursor);
        View.EditableFocusChanged += focus =>
        {
            EditableFocus = focus;
            if (focus is WebEditableFocus.Field)
                FieldsFocused++;
            _ui.RequestFrame();
        };
    }

    /// <summary>Whether an element that takes text has focus in the page, in any of its frames, as the view last said: for
    /// bringing up a keyboard as a field is focused, and typing into it through <see cref="Type(IReadOnlyList{TextEdit})"/>.
    /// </summary>
    public WebEditableFocus EditableFocus { get; private set; } = new WebEditableFocus.None();

    /// <summary>How many times a field has gained focus in the page, counting each though it looks like the last: one more
    /// than an app last saw is a field newly focused, to bring up a keyboard for.</summary>
    public int FieldsFocused { get; private set; }

    internal string PopupImageId { get; }

    /// <summary>The popup shown over the page (a <c>&lt;select&gt;</c>'s list), once it has a frame; null while none
    /// shows.</summary>
    private WebPopup? _popup;
    private bool _popupHasFrame;

    internal WebPopup? Popup => _popupHasFrame ? _popup : null;

    /// <summary>Whether the page has a popup open over it (a <c>&lt;select&gt;</c>'s list), which its keys move through.</summary>
    public bool PopupShown => _popup != null;

    /// <summary>Presses each of <paramref name="keys"/> in the page, down then up, with Shift held when
    /// <paramref name="shift"/>, as its own keyboard would, to whatever has focus in it.</summary>
    public void Press(IReadOnlyList<KeyboardKey> keys, bool shift)
    {
        if (_disposed)
            return;
        View.SetFocus(true);
        var modifiers = shift ? WebInputModifiers.Shift : WebInputModifiers.None;
        foreach (var key in keys)
        {
            var code = WebKeys.VirtualKeyOf(key);
            var native = WebKeys.NativeKeyCodeOf(key);
            View.SendKey(WebKeyEventKind.RawKeyDown, code, native, '\0', modifiers, isSystemKey: false);
            if (key is KeyboardKey.Enter)
                View.SendKey(WebKeyEventKind.Char, '\r', '\r', '\r', modifiers, isSystemKey: false);
            else if (key is KeyboardKey.Space)
                View.SendKey(WebKeyEventKind.Char, ' ', ' ', ' ', modifiers, isSystemKey: false);
            View.SendKey(WebKeyEventKind.KeyUp, code, native, '\0', modifiers, isSystemKey: false);
        }
    }

    /// <summary>Sends the page what an on-screen keyboard typing in place sent (<see cref="TextEdit"/>s), as its own key
    /// events (<see cref="WebTyping.KeysOf(IReadOnlyList{TextEdit})"/>), to whatever element has focus in it, in whichever
    /// frame; the view is kept focused for them though focus in the UI is on the keyboard's keys.</summary>
    public void Type(IReadOnlyList<TextEdit> edits)
    {
        if (_disposed || edits.Count == 0)
            return;
        View.SetFocus(true);
        foreach (var key in WebTyping.KeysOf(edits))
            View.SendKey(key.Kind, key.WindowsKeyCode, key.NativeKeyCode, key.Character, key.Modifiers, isSystemKey: false);
    }

    /// <summary>The browser behind the page, to navigate, run script in, and exchange messages with.</summary>
    public IWebView View { get; }

    internal string ImageId { get; }

    internal bool HasFrame { get; private set; }

    /// <summary>What the page's element shows before its first frame: the view's own background, so it does not
    /// change color as the view starts painting.</summary>
    internal uint Background { get; }

    /// <summary>The image holding the page's latest frame, to draw as a picture anywhere and at any size,
    /// such as while it moves out of its element; null before the first frame.</summary>
    public string? FrameImageId => HasFrame ? ImageId : null;

    internal MouseCursor Cursor { get; private set; } = MouseCursor.Default;

    /// <summary>How many of the UI's units a CSS pixel of the page takes, as it was last shown.</summary>
    internal float Scale => _scale;

    public static WebPage Open(Ui ui, IWebViewFactory factory, string url, WebViewSetup? setup = null)
    {
        var page = new WebPage(ui, factory, setup ?? new WebViewSetup());
        page.View.Navigate(url);
        return page;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        View.Dispose();
        _ui.RemoveImage(ImageId);
        _ui.RemoveImage(PopupImageId);
    }

    /// <summary>Lays the page out at <paramref name="rect"/>'s size divided by <paramref name="scale"/>, in CSS pixels,
    /// rendering each at <paramref name="ratio"/> device pixels, or at what it takes on screen (the UI's
    /// <paramref name="pixelScale"/> times the scale) when none is given.</summary>
    internal void Fit(UiRect rect, float pixelScale, float scale, float? ratio)
    {
        var rendered = ratio ?? pixelScale * scale;
        var widthPx = Math.Max(1, (int)MathF.Round(rect.Width / scale * rendered));
        var heightPx = Math.Max(1, (int)MathF.Round(rect.Height / scale * rendered));
        if (widthPx == _widthPx && heightPx == _heightPx && rendered == _ratio && scale == _scale)
            return;
        (_widthPx, _heightPx, _ratio, _scale) = (widthPx, heightPx, rendered, scale);
        View.Resize(widthPx, heightPx, rendered);
    }

    /// <summary>A point in the element, in the UI's units, as the page's CSS pixels.</summary>
    private PointF ToPage(float x, float y) => new(x / _scale, y / _scale);

    internal void Focus(bool focused)
    {
        if (focused == _focused)
            return;
        _focused = focused;
        if (!focused)
            ReleaseHeldKeys();
        View.SetFocus(focused);
    }

    internal void Point(Ui ui, UiRect rect, Interaction interaction)
    {
        var input = ui.Input;
        // The page scrolls and drags for itself.
        ui.KeepPointerDrag(interaction.Id);
        var following = !input.PointerLocked && (interaction.Hovered || interaction.Held || _rightDown || _middleDown);
        if (!following)
        {
            if (_pointerInside)
                View.SendMouseLeave();
            _pointerInside = false;
            _pointer = new PointF(float.NaN, float.NaN);
            return;
        }
        _pointerInside = true;
        ui.SetCursor(Cursor);
        var at = ToPage(input.Pointer.X - rect.X, input.Pointer.Y - rect.Y);
        // A popup drawn moved back inside the view is pressed where the page placed it.
        var popup = Popup;
        if (popup != null)
        {
            // The popup's places are the page's, in CSS pixels, as the point now is.
            var (x, y) = popup.Value.ToPage(at.X, at.Y);
            at = new PointF(x, y);
        }
        var modifiers = ModifiersOf(input);
        if (at != _pointer)
        {
            _pointer = at;
            View.SendMouseMove(at.X, at.Y, modifiers);
        }
        if (interaction.Pressed)
            View.SendMouseButton(at.X, at.Y, WebMouseButton.Left, true, Math.Max(1, interaction.ClickCount), modifiers);
        if (interaction.Held && input.WasReleased(PointerButton.Left))
            View.SendMouseButton(at.X, at.Y, WebMouseButton.Left, false, 1, modifiers);
        _rightDown = Button(input, interaction.Hovered, PointerButton.Right, WebMouseButton.Right, _rightDown, at, modifiers);
        _middleDown = Button(input, interaction.Hovered, PointerButton.Middle, WebMouseButton.Middle, _middleDown, at, modifiers);
        if (interaction.Hovered && (input.ScrollX != 0f || input.ScrollY != 0f))
            View.SendMouseWheel(at.X, at.Y, input.ScrollX * WheelStep, input.ScrollY * WheelStep, modifiers);
    }

    internal void Type(UiInput input)
    {
        var modifiers = ModifiersOf(input);
        foreach (var stroke in input.Keys)
        {
            _heldKeys.Add(stroke.Key);
            var native = WebKeys.NativeKeyCodeOf(stroke.Key);
            View.SendKey(WebKeyEventKind.RawKeyDown, WebKeys.VirtualKeyOf(stroke.Key), native, '\0', modifiers, isSystemKey: false);
        }
        foreach (var c in input.Text)
            View.SendKey(WebKeyEventKind.Char, c, c, c, WebInputModifiers.None, isSystemKey: false);
        foreach (var stroke in input.ReleasedKeys)
        {
            if (!_heldKeys.Remove(stroke.Key))
                continue;
            var native = WebKeys.NativeKeyCodeOf(stroke.Key);
            View.SendKey(WebKeyEventKind.KeyUp, WebKeys.VirtualKeyOf(stroke.Key), native, '\0', modifiers, isSystemKey: false);
        }
        input.TakeKey(KeyboardKey.Tab);
    }

    private const float WheelStep = 40f;

    private bool Button(UiInput input, bool hovered, PointerButton button, WebMouseButton webButton, bool down, PointF at, WebInputModifiers modifiers)
    {
        if (!down && hovered && input.WasPressed(button))
        {
            View.SendMouseButton(at.X, at.Y, webButton, true, 1, modifiers);
            return true;
        }
        if (down && (input.WasReleased(button) || !input.IsDown(button)))
        {
            View.SendMouseButton(at.X, at.Y, webButton, false, 1, modifiers);
            return false;
        }
        return down;
    }

    private void ReleaseHeldKeys()
    {
        foreach (var key in _heldKeys)
        {
            var native = WebKeys.NativeKeyCodeOf(key);
            View.SendKey(WebKeyEventKind.KeyUp, WebKeys.VirtualKeyOf(key), native, '\0', WebInputModifiers.None, isSystemKey: false);
        }
        _heldKeys.Clear();
    }

    private void Show(bool shown, int widthPx, int heightPx)
    {
        if (!shown)
            return;
        Volatile.Write(ref _frameSizePx, widthPx > 0 && heightPx > 0 ? ((long)widthPx << 32) | (uint)heightPx : 0L);
        HasFrame = true;
        _ui.RequestFrame();
    }

    /// <summary>
    /// Where the latest frame is drawn in <paramref name="rect"/>, the element it shows in: all of it, unless the frame
    /// is one the browser painted before it was last resized, smaller than the element now is, which is drawn at its
    /// own size from the element's top left, the rest of it showing <see cref="Background"/>, as the page itself lays
    /// out from there, rather than stretched to the new size until a frame of it arrives. A frame larger than the
    /// element, or of a size not known, fills it.
    /// </summary>
    internal UiRect FrameRect(UiRect rect)
    {
        var size = Volatile.Read(ref _frameSizePx);
        if (size == 0L || _ratio <= 0f)
            return rect;
        var widthPx = (int)(size >> 32);
        var heightPx = (int)(size & 0xFFFFFFFF);
        if ((widthPx == _widthPx && heightPx == _heightPx) || widthPx > _widthPx || heightPx > _heightPx)
            return rect;
        var unitsPerPixel = _scale / _ratio;
        return new UiRect(rect.X, rect.Y, widthPx * unitsPerPixel, heightPx * unitsPerPixel);
    }

    private static WebInputModifiers ModifiersOf(UiInput input)
    {
        var modifiers = WebInputModifiers.None;
        var keys = input.Modifiers;
        if ((keys & KeyModifiers.Shift) != 0) modifiers |= WebInputModifiers.Shift;
        if ((keys & KeyModifiers.Control) != 0) modifiers |= WebInputModifiers.Control;
        if ((keys & KeyModifiers.Alt) != 0) modifiers |= WebInputModifiers.Alt;
        if ((keys & KeyModifiers.Super) != 0) modifiers |= WebInputModifiers.Meta;
        if (input.IsDown(PointerButton.Left)) modifiers |= WebInputModifiers.LeftMouseButton;
        if (input.IsDown(PointerButton.Middle)) modifiers |= WebInputModifiers.MiddleMouseButton;
        if (input.IsDown(PointerButton.Right)) modifiers |= WebInputModifiers.RightMouseButton;
        return modifiers;
    }

    private static MouseCursor CursorOf(WebCursor cursor) => cursor switch
    {
        WebCursor.Hand or WebCursor.Pointer => MouseCursor.Hand,
        WebCursor.Text => MouseCursor.Text,
        WebCursor.Crosshair => MouseCursor.Crosshair,
        WebCursor.ResizeHorizontal => MouseCursor.ResizeHorizontal,
        WebCursor.ResizeVertical => MouseCursor.ResizeVertical,
        _ => MouseCursor.Default,
    };

    private void PlacePopup(WebPopup? popup)
    {
        _popup = popup;
        if (popup == null)
        {
            _popupHasFrame = false;
            _ui.RemoveImage(PopupImageId);
        }
        _ui.RequestFrame();
    }

    private void ShowPopup(bool shown)
    {
        if (!shown || _popup == null)
            return;
        _popupHasFrame = true;
        _ui.RequestFrame();
    }

    private sealed class FrameSink(WebPage page) : IWebViewFrameSink
    {
        public void OnPopup(WebPopup? popup) => page.PlacePopup(popup);

        public void OnPopupPixels(int widthPx, int heightPx, ReadOnlySpan<byte> rgbaTopDown) =>
            page.ShowPopup(page._ui.SetImage(page.PopupImageId, widthPx, heightPx, rgbaTopDown));

        public bool OnPopupSharedTexture(in SharedTexture texture)
        {
            var shown = page._ui.SetSharedTextureImage(page.PopupImageId, texture);
            page.ShowPopup(shown);
            return shown;
        }

        public bool AcceptsSharedTextures(SharedTextureKind kind) => page._ui.SupportsSharedTextures(kind);

        public void OnPixels(int widthPx, int heightPx, ReadOnlySpan<byte> rgbaTopDown) =>
            page.Show(page._ui.SetImage(page.ImageId, widthPx, heightPx, rgbaTopDown), widthPx, heightPx);

        public bool OnSharedTexture(in SharedTexture texture)
        {
            var shown = page._ui.SetSharedTextureImage(page.ImageId, texture);
            page.Show(shown, texture.WidthPx, texture.HeightPx);
            return shown;
        }
    }
}

public static partial class UiWidgets
{
    /// <summary>Shows <paramref name="page"/> in an element laid out by <paramref name="box"/>, sized to it
    /// in device pixels, drawn like any other picture so it clips, fades and transforms with what holds
    /// it. A press in it gives it focus, which takes text, so app shortcuts should check
    /// <see cref="Ui.WantsTextInput"/>; while it has focus it gets the keys and text, Tab included.
    /// <paramref name="scale"/> is how many of the UI's units each CSS pixel of the page takes: the page lays out at the
    /// element's size divided by it, and the pointer reaches it where it shows; a page laid out at a phone's size fits a
    /// smaller element at less than 1. <paramref name="pixelRatio"/> is the device pixels each CSS pixel renders at, the
    /// page's <c>devicePixelRatio</c>, its frames drawn scaled to the element: by default what a CSS pixel takes on
    /// screen, so the page is painted at the element's own pixels; a page shown small renders at a phone's ratio
    /// with one.</summary>
    public static void WebView(this Ui ui, string id, WebPage page, Box box = default, float scale = 1f, float? pixelRatio = null)
    {
        if (!(scale > 0f) || float.IsInfinity(scale))
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "A page's scale is a positive number.");
        if (pixelRatio != null && (!(pixelRatio.Value > 0f) || float.IsInfinity(pixelRatio.Value)))
            throw new ArgumentOutOfRangeException(nameof(pixelRatio), pixelRatio, "A page's pixel ratio is a positive number.");
        var i = ui.Interact(id);
        var input = ui.Input;
        if (i.Pressed || (i.Hovered && (input.WasPressed(PointerButton.Right) || input.WasPressed(PointerButton.Middle))))
            ui.Focus(i.Id);
        var focused = ui.HasFocus(i.Id);
        page.Focus(focused);
        if (ui.TryGetRect(i.Id, out var rect))
        {
            page.Fit(rect, ui.PixelScale, scale, pixelRatio);
            page.Point(ui, rect, i);
        }
        if (focused)
            page.Type(input);
        using (ui.Box(i.Id, box))
            ui.Paint(page, static (painter, shown) => Picture(painter, shown));
    }

    private static void Picture(UiPainter painter, WebPage page)
    {
        if (!page.HasFrame)
        {
            painter.FillRect(painter.Rect, page.Background);
            return;
        }
        var frame = page.FrameRect(painter.Rect);
        if (frame != painter.Rect)
            painter.FillRect(painter.Rect, page.Background);
        painter.Image(frame, page.ImageId);
        var popup = page.Popup;
        if (popup != null)
        {
            var shown = popup.Value.Shown;
            var scale = page.Scale;
            painter.Image(new UiRect(painter.Rect.X + shown.X * scale, painter.Rect.Y + shown.Y * scale, shown.Width * scale, shown.Height * scale),
                page.PopupImageId);
        }
    }
}
