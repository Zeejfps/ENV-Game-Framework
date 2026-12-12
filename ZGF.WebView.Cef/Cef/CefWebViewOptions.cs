namespace ZGF.WebView.Cef;

public enum CefPaintPath
{
    /// <summary>Frames stay on the GPU as shared textures when the canvas can import them, else pixels.</summary>
    PreferAccelerated,
    /// <summary>Frames are always copied out as pixels (CEF's <c>OnPaint</c>).</summary>
    Software,
}

public sealed record CefWebViewOptions
{
    public CefPaintPath PaintPath { get; init; } = CefPaintPath.PreferAccelerated;

    /// <summary>The most frames per second CEF paints a page at; CEF caps it at 60.</summary>
    public int FrameRate { get; init; } = 60;

    /// <summary>Writes each web view's paints per second and their cost to stderr once a second.</summary>
    public bool ReportPaintStats { get; init; }

    /// <summary>Where Chromium keeps its profile: cookies, local storage, caches and its log. Only one
    /// process at a time may use a folder, so each running copy of an app needs its own.</summary>
    public string ProfileFolder { get; init; } = CefPaths.CacheRoot;

    /// <summary>Whether pages may play sound and video before the user has pressed anything in them, as an
    /// app hosting games wants; a browser's default is that they may not.</summary>
    public bool AutoplayWithoutGesture { get; init; }

    /// <summary>Whether Chromium leaves the macOS keychain alone, encrypting cookies under its fixed built-in key
    /// rather than one it keeps there, so the user is never asked to let the app read Chromium's keychain item.
    /// Changes nothing elsewhere.</summary>
    public bool KeepOutOfKeychain { get; init; }

    /// <summary>Schemes of the app's own (lower case letters, digits, <c>+</c>, <c>-</c> and <c>.</c>, starting with a
    /// letter) that its pages may be at, as <c>app</c> for <c>app://example</c>: each is a standard, secure scheme, so an
    /// address of it has an origin of its own and is a secure context, as <c>https</c> is, which <c>fetch</c> and CORS
    /// work on. The engine knows of no server for one, so a view answers its requests itself
    /// (<see cref="ZGF.Gui.WebViewSetup.Serve"/>). Fixed once the engine starts.</summary>
    public IReadOnlyList<string> Schemes { get; init; } = [];

    /// <summary>The GPU Chromium draws pages on, on Windows: the canvas's (<see cref="ZGF.Gui.ICanvas.GpuAdapter"/>),
    /// so the shared textures it hands over open there. Null leaves Chromium on Windows' default adapter, which on a
    /// machine with two GPUs need not be the one the app's window is drawn on. Ignored elsewhere.</summary>
    public ZGF.Gui.GpuAdapterLuid? GpuAdapter { get; init; }
}
