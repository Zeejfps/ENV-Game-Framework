namespace ZGF.Gui;

/// <summary>
/// A single off-screen-rendered web view. Lives in core <c>ZGF.Gui</c> next to
/// <see cref="IClipboard"/> so the <see cref="Views.WebViewView"/> widget can be written and resolved
/// without referencing any web engine; the concrete implementation (CEF) is an opt-in package that an
/// app pulls in with <c>UseCefWebView()</c>. All members are used on the UI thread; the implementation
/// marshals any engine callbacks onto it.
/// <para>The engine renders off-screen and pushes each frame to the <see cref="IWebViewFrameSink"/> it was
/// created with, which hands it to the canvas as an image, so a web view composes with the rest of the
/// canvas exactly like an <see cref="Views.ImageView"/>.</para>
/// </summary>
public interface IWebView : IDisposable
{
    // --- Navigation / content -------------------------------------------------
    void Navigate(string url);
    void LoadHtml(string html, string baseUrl = "about:blank");
    void GoBack();
    void GoForward();
    void Reload();

    // --- Audio ----------------------------------------------------------------
    /// <summary>Silences everything the view plays, in every frame, or lets it be heard again. The page is not told
    /// and its media go on playing. Kept across navigations; a view starts unmuted.</summary>
    void SetAudioMuted(bool muted);

    // --- Device -----------------------------------------------------------------
    /// <summary>Tells the view's pages, in every frame (another origin's included), that they run on
    /// <paramref name="device"/> rather than the desktop they do: its user agent and client hints, its screen and the way
    /// it is held, and touch rather than a mouse (the pointer's presses reach them as touches); null, the desktop again.
    /// The view keeps its own size: the screen is only what the pages read. Kept across navigations; a view starts as the desktop. What a page read as it started (its user
    /// agent, whether it has touch) changes for it only once it loads again; a new screen size or orientation reaches it
    /// at once, as a turn of a phone does.</summary>
    void Emulate(WebDeviceEmulation? device);

    // --- Scripting / JS<->C# bridge ------------------------------------------
    /// <summary>Runs <paramref name="js"/> in the page's top frame (fire-and-forget).</summary>
    void ExecuteScript(string js);

    /// <summary>C# → page: delivers <paramref name="json"/> to a <c>window.zgf.onmessage</c> handler
    /// the page installs.</summary>
    void PostMessage(string json);

    /// <summary>Page → C#: raised (on the UI thread) when the page calls
    /// <c>window.zgf.postMessage(string)</c>.</summary>
    event Action<string>? MessageReceived;

    // --- Page state -----------------------------------------------------------
    event Action<string>? TitleChanged;
    event Action<string>? UrlChanged;

    /// <summary>Raised (on the UI thread) with the address a page asks to open in a window of its own (<c>window.open</c>,
    /// a link with a <c>target</c>), from any of its frames, on a click or key the user gave it. The view opens no window
    /// of its own, so where it goes is the host's to choose, as the system's browser, or nowhere; one asked for without
    /// the user's gesture is dropped, as a browser's popup blocker drops it.</summary>
    event Action<string>? WindowRequested;

    /// <summary>Raised (on the UI thread) when the page requests a different mouse cursor.</summary>
    event Action<WebCursor>? CursorChanged;

    /// <summary>Raised (on the UI thread) when an element that takes text gains focus, or focus leaves it, in any frame of
    /// the page, a cross-origin frame included (as a payment form's): for a host with no keyboard to bring one up. Raised
    /// each time a field gains focus, though it looks like the last (as the next field of a form in another origin's frame,
    /// whose bounds are not known), and once focus leaves the fields.</summary>
    event Action<WebEditableFocus>? EditableFocusChanged;

    // --- Off-screen surface (UI thread only) ----------------------------------
    /// <summary>Sizes the off-screen browser to <paramref name="widthPx"/> × <paramref name="heightPx"/>
    /// device pixels rendered at <paramref name="dpiScale"/>, which its pages read as their <c>devicePixelRatio</c>, a new
    /// one taking effect at once. No-op if unchanged.</summary>
    void Resize(int widthPx, int heightPx, float dpiScale);

    // --- Input forwarding (widget-local logical points) -----------------------
    void SendMouseMove(float x, float y, WebInputModifiers modifiers);
    void SendMouseLeave();
    void SendMouseButton(float x, float y, WebMouseButton button, bool pressed, int clickCount, WebInputModifiers modifiers);
    void SendMouseWheel(float x, float y, float deltaX, float deltaY, WebInputModifiers modifiers);
    void SendKey(WebKeyEventKind kind, int windowsKeyCode, int nativeKeyCode, char character, WebInputModifiers modifiers, bool isSystemKey);
    void SetFocus(bool focused);
}

/// <summary>A device a web view's pages are told they run on (<see cref="IWebView.Emulate"/>): an Android phone or tablet
/// whose screen is <see cref="ScreenWidth"/> by <see cref="ScreenHeight"/> CSS pixels, held upright while it is taller
/// than wide, on its side while wider.</summary>
public sealed record WebDeviceEmulation
{
    public required WebDeviceKind Kind { get; init; }
    public required int ScreenWidth { get; init; }
    public required int ScreenHeight { get; init; }

    /// <summary>Whether the device is held on its side.</summary>
    public bool IsLandscape => ScreenWidth > ScreenHeight;
}

/// <summary>The kinds of device a web view can pass for. Each is Android running the view's own engine, so its user agent
/// names the engine it is.</summary>
public enum WebDeviceKind
{
    /// <summary>A phone: its user agent says <c>Mobile</c>, and so do its client hints.</summary>
    AndroidPhone,

    /// <summary>A tablet: touch and a phone's layout of the page, but no <c>Mobile</c> in its user agent, as Android's
    /// tablets say.</summary>
    AndroidTablet,
}

/// <summary>Creates <see cref="IWebView"/> instances. Registered on the <see cref="Context"/> by the
/// engine package (see <c>UseCefWebView()</c>); a <see cref="Views.WebViewView"/> resolves it and
/// tolerates its absence by drawing a placeholder — the same interface-in-core, resolved-from-Context
/// pattern text-input widgets use for <see cref="IClipboard"/>.</summary>
public interface IWebViewFactory
{
    /// <summary>Creates a web view that delivers its frames to <paramref name="frames"/>.</summary>
    IWebView Create(IWebViewFrameSink frames, WebViewSetup setup);
}

/// <summary>What a web view is created with, fixed for its life.</summary>
public sealed record WebViewSetup
{
    /// <summary>Scripts run in the top frame of every document the view loads, in order, before any of the
    /// page's own: for globals a page expects its host to have put there.</summary>
    public IReadOnlyList<string> DocumentStartScripts { get; init; } = [];

    /// <summary>Scripts run in every frame of every document the view loads, subframes included, in order, before any of
    /// the frame's own and, in the top frame, before <see cref="DocumentStartScripts"/>: for what must hold in a page's
    /// frames too, as an API the host answers in place of the engine's. A subframe has no bridge to the host
    /// (<c>window.zgf</c>), so such a script reaches the host through its top frame.</summary>
    public IReadOnlyList<string> FrameStartScripts { get; init; } = [];

    /// <summary>The color, ARGB, the view shows before a document has painted and wherever a document paints no
    /// background of its own; also what its element shows before the view's first frame. Opaque: its alpha is ignored.
    /// White, as a browser starts, unless set: a page with a dark background set it to that, or the view flashes white
    /// as it loads.</summary>
    public uint Background { get; init; } = 0xFFFFFFFF;

    /// <summary>Asked of every request of every frame before it leaves, with its method and URL: whether it may. Null lets
    /// all through. Called off the UI thread, on the engine's own, which it holds up, so it must be quick and must not throw.
    /// </summary>
    public Func<string, string, bool>? AllowRequest { get; init; }

    /// <summary>Asked of every request of every frame that <see cref="AllowRequest"/> let through, with its method and URL:
    /// the answer to give it here, or null to let it go out. An answer is the whole response, so a page of an origin the
    /// engine knows no server for (a scheme of the app's own, which the engine must have been told of as it started) can
    /// be shown, and a page of any origin given headers of its own. Called off the UI thread, on the engine's own, which it
    /// holds up, so it must be quick and must not throw.</summary>
    public Func<string, string, WebResource?>? Serve { get; init; }
}

/// <summary>A response a web view's host gives a request itself (<see cref="WebViewSetup.Serve"/>): its status, its
/// content type, its headers and its whole body.</summary>
public sealed record WebResource
{
    public int Status { get; init; } = 200;

    /// <summary>The body's type, as <c>text/html</c>; a <c>charset</c> parameter, if any, is the body's encoding.</summary>
    public required string ContentType { get; init; }

    public required ReadOnlyMemory<byte> Body { get; init; }

    /// <summary>Further headers, by name; a name the engine sets itself (the content type and length) is ignored.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();
}

/// <summary>Receives a web view's painted frames on the UI thread. Each frame is valid only for the
/// call it arrives in.</summary>
public interface IWebViewFrameSink
{
    /// <summary>Asked before the engine starts painting: whether frames may arrive as
    /// <see cref="OnSharedTexture"/> of <paramref name="kind"/> instead of pixels.</summary>
    bool AcceptsSharedTextures(SharedTextureKind kind);

    /// <summary>A frame as straight-alpha RGBA8 rows, top row first.</summary>
    void OnPixels(int widthPx, int heightPx, ReadOnlySpan<byte> rgbaTopDown);

    /// <summary>A frame as a GPU texture. Returns false when it could not be imported.</summary>
    bool OnSharedTexture(in SharedTexture texture);

    /// <summary>Where the page's popup (a <c>&lt;select&gt;</c>'s list, a date picker) is drawn over its frame, in the view's
    /// logical points from its top left, or null once it is hidden. Its frames arrive apart from the page's, through
    /// <see cref="OnPopupPixels"/> or <see cref="OnPopupSharedTexture"/>; a sink that ignores them shows no popups.</summary>
    void OnPopup(WebPopup? popup) { }

    /// <summary>A frame of the popup as straight-alpha RGBA8 rows, top row first.</summary>
    void OnPopupPixels(int widthPx, int heightPx, ReadOnlySpan<byte> rgbaTopDown) { }

    /// <summary>A frame of the popup as a GPU texture. Returns false when it could not be imported.</summary>
    bool OnPopupSharedTexture(in SharedTexture texture) => false;
}

/// <summary>A rectangle in a web view, in its logical points from its top left.</summary>
public readonly record struct WebRect(float X, float Y, float Width, float Height)
{
    public bool Contains(float x, float y) => x >= X && y >= Y && x < X + Width && y < Y + Height;
}

/// <summary>A page's popup shown: where it is drawn (<see cref="Shown"/>, kept inside the view) and where the page placed it
/// (<see cref="Placed"/>, which may run past the view's edge), so a press on what is drawn reaches the popup where the page
/// has it.</summary>
public readonly record struct WebPopup(WebRect Placed, WebRect Shown)
{
    /// <summary>A popup the page placed at <paramref name="placed"/> in a view <paramref name="viewWidth"/> by
    /// <paramref name="viewHeight"/>, moved back inside it where it runs past the right or the bottom (as a list opening under a
    /// field near the bottom), then past the left or the top; one larger than the view keeps its top left in the view.</summary>
    public static WebPopup Inside(WebRect placed, float viewWidth, float viewHeight)
    {
        var x = placed.X;
        var y = placed.Y;
        if (x + placed.Width > viewWidth)
            x = viewWidth - placed.Width;
        if (y + placed.Height > viewHeight)
            y = viewHeight - placed.Height;
        x = MathF.Max(0f, x);
        y = MathF.Max(0f, y);
        return new WebPopup(placed, placed with { X = x, Y = y });
    }

    /// <summary>Where a point at <paramref name="x"/>, <paramref name="y"/> in the view reaches the page: on the popup as drawn,
    /// the same point of the popup where the page placed it; elsewhere, itself.</summary>
    public (float X, float Y) ToPage(float x, float y) =>
        Shown.Contains(x, y) ? (x - Shown.X + Placed.X, y - Shown.Y + Placed.Y) : (x, y);
}

/// <summary>Whether an element that takes text has focus in a web view's page.</summary>
public abstract record WebEditableFocus
{
    private WebEditableFocus() { }

    /// <summary>No element that takes text has focus.</summary>
    public sealed record None : WebEditableFocus;

    /// <summary>One has, in some frame of the page. <paramref name="Bounds"/> is where it is in the view, known only for one in
    /// the top frame (a frame's own coordinates say nothing of where the frame is); <paramref name="MultiLine"/> whether it
    /// takes several lines (a <c>&lt;textarea&gt;</c>).</summary>
    public sealed record Field(WebRect? Bounds, bool MultiLine) : WebEditableFocus;
}

/// <summary>
/// Which element taking text has focus, from what each frame of a page reports as focus moves within it. Frames of other
/// origins report from processes of their own, so reports can arrive out of order: each says when focus moved, on a clock
/// every process of the machine shares (<see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>), and one older than the
/// newest taken is dropped, as is one from before the page was last replaced; a frame saying it lost a field is taken only
/// while it was the frame holding it. So a late word from the frame focus left, that it gained a field or lost one, never
/// overrides the field focus went to. Pure.
/// </summary>
public sealed class EditableFocusTracker
{
    private string? _frame;
    private long _newest = long.MinValue;

    public WebEditableFocus Current { get; private set; } = new WebEditableFocus.None();

    /// <summary>Takes a frame's report of focus moving at <paramref name="at"/>; true when a field gained focus, each time one
    /// does, or when focus left the fields.</summary>
    public bool Report(string frame, WebEditableFocus focus, long at)
    {
        if (at < _newest)
            return false;
        switch (focus)
        {
            case WebEditableFocus.Field:
                // Each report of a field is a field newly focused: frames report only as focus moves.
                _newest = at;
                _frame = frame;
                Current = focus;
                return true;
            case WebEditableFocus.None:
                if (_frame != frame)
                    return false;
                _newest = at;
                _frame = null;
                if (Current is WebEditableFocus.None)
                    return false;
                Current = focus;
                return true;
            default:
                throw new ArgumentOutOfRangeException(nameof(focus), focus, null);
        }
    }

    /// <summary>The page was replaced at <paramref name="at"/>: nothing in it has focus, and nothing its documents reported
    /// before then counts. True when <see cref="Current"/> changed.</summary>
    public bool Reset(long at)
    {
        _frame = null;
        _newest = Math.Max(_newest, at);
        if (Current is WebEditableFocus.None)
            return false;
        Current = new WebEditableFocus.None();
        return true;
    }
}

/// <summary>Modifier / mouse-button state carried by a forwarded web-view input event. An
/// engine-neutral subset the implementation maps onto its own flags.</summary>
[Flags]
public enum WebInputModifiers
{
    None = 0,
    Shift = 1 << 0,
    Control = 1 << 1,
    Alt = 1 << 2,
    Meta = 1 << 3,
    LeftMouseButton = 1 << 4,
    MiddleMouseButton = 1 << 5,
    RightMouseButton = 1 << 6,
}

public enum WebMouseButton
{
    Left,
    Middle,
    Right,
}

/// <summary>Kind of a forwarded key event, mirroring CEF's key-event types.</summary>
public enum WebKeyEventKind
{
    RawKeyDown,
    KeyDown,
    KeyUp,
    Char,
}

/// <summary>Engine-neutral subset of the cursor a page can request; the widget maps it onto the
/// host's own cursor type.</summary>
public enum WebCursor
{
    Default,
    Pointer,
    Hand,
    Text,
    Crosshair,
    ResizeHorizontal,
    ResizeVertical,
    Wait,
    Progress,
    NotAllowed,
    None,
}
