using ZGF.Desktop;
using ZGF.Gui.Immediate.Widgets;
using ZGF.KeyboardModule;

namespace ZGF.Gui.Immediate.Tests;

/// <summary>An on-screen keyboard typing into a web page (<see cref="UiWidgets.TypeIntoPage"/>): entry owns the input from the
/// frame it begins, and the right stick scrolls the page under the keyboard.</summary>
public sealed class PageTypingTests
{
    private static readonly KeyboardWords Words = new("Space", "Shift", "Delete", "Done", "Search", "Enter", "Type", "Close",
        "Caret back", "Caret forward", "Letters", "Symbols", "Accents");

    private readonly BuiltInKeyboard _keyboard = new(Words, new KeyboardLook(KeyHeight: 40f, FontSize: 16f, Gap: 6f, Padding: 8f, MaxWidth: 1000f));
    private readonly RecordingViews _web = new();
    private readonly UiFrames _frames;
    private WebPage? _page;
    private bool _typing;
    private bool _enterSubmits = true;

    public PageTypingTests()
    {
        _frames = new UiFrames(new DefaultUiState(), width: 1200f, height: 800f, body: ui =>
        {
            ui.TextEntry = _keyboard;
            ui.TextLanguage = "en";
            using var screen = ui.Screen();
            _page ??= WebPage.Open(ui, _web, "https://pay.example/");
            if (_typing)
                _typing = ui.TypeIntoPage("typing", _page, new UiRect(0f, 0f, 0f, 0f), enterSubmits: _enterSubmits,
                    scrollAt: new ZGF.Geometry.PointF(100f, 100f));
            ui.WebView("page", _page, new Box { Width = Sizing.Fixed(600f), Height = Sizing.Fixed(400f) });
        })
        {
            FrameTime = 1f / 60f,
        };
        _frames.Frame();
        var page = _frames.RectOf("page");
        _frames.Click(page.X + 10f, page.Y + 10f).Frame();
        _web.View!.Events.Clear();
    }

    private IEnumerable<string> Keys => _web.View!.Events.Where(e => e.StartsWith("key "));

    [Fact]
    public void A_key_typed_the_frame_entry_begins_reaches_the_page_once()
    {
        _typing = true;
        _frames.Key(KeyboardKey.Alpha4).Type("4").ReleaseKey(KeyboardKey.Alpha4).Frame(3);

        Assert.Single(Keys, e => e == "key Char 52");
    }

    [Fact]
    public void Enter_pressed_the_frame_entry_begins_never_reaches_a_page_it_may_not_submit()
    {
        _typing = true;
        _enterSubmits = false;
        _frames.Key(KeyboardKey.Enter).ReleaseKey(KeyboardKey.Enter).Frame(3);

        Assert.DoesNotContain(Keys, e => e.EndsWith(" 13"));
    }

    [Fact]
    public void The_right_stick_scrolls_the_page_under_the_keyboard()
    {
        _typing = true;
        _frames.Frame(2);

        _frames.MoveGamepadStick(GamepadStick.Right, 0f, 1f).Frame(3);

        Assert.Contains(_web.View!.Events, e => e.StartsWith("wheel ") && e.Contains(",-"));
    }

    [Fact]
    public void The_right_stick_held_still_under_the_keyboard_asks_for_animation_frames_so_each_frame_counts_time()
    {
        _typing = true;
        _frames.Frame(300);
        Assert.False(_frames.UpdateRequested);

        _frames.MoveGamepadStick(GamepadStick.Right, 0f, 1f).Frame(3);

        // The host gives a frame the time since the last only after one that asked for an animation or an update: a frame
        // asked for any other way has none, and the stick held still would scroll nothing.
        Assert.True(_frames.UpdateRequested);
    }

    private sealed class RecordingViews : IWebViewFactory
    {
        public RecordingView? View { get; private set; }

        public IWebView Create(IWebViewFrameSink frames, WebViewSetup setup) => View = new RecordingView();
    }

    private sealed class RecordingView : IWebView
    {
        public List<string> Events { get; } = [];

        public event Action<string>? MessageReceived { add { } remove { } }
        public event Action<string>? TitleChanged { add { } remove { } }
        public event Action<string>? UrlChanged { add { } remove { } }
        public event Action<string>? WindowRequested { add { } remove { } }
        public event Action<WebCursor>? CursorChanged { add { } remove { } }
        public event Action<WebEditableFocus>? EditableFocusChanged { add { } remove { } }

        public void Navigate(string url) { }
        public void LoadHtml(string html, string baseUrl = "about:blank") { }
        public void GoBack() { }
        public void GoForward() { }
        public void Reload() { }
        public void Emulate(WebDeviceEmulation? device) { }
        public void SetAudioMuted(bool muted) { }
        public void ExecuteScript(string js) { }
        public void PostMessage(string json) { }
        public void Resize(int widthPx, int heightPx, float dpiScale) { }
        public void SendMouseMove(float x, float y, WebInputModifiers modifiers) { }
        public void SendMouseLeave() { }
        public void SendMouseButton(float x, float y, WebMouseButton button, bool pressed, int clickCount, WebInputModifiers modifiers) { }
        public void SendMouseWheel(float x, float y, float deltaX, float deltaY, WebInputModifiers modifiers) =>
            Events.Add($"wheel {deltaX},{deltaY}");
        public void SendKey(WebKeyEventKind kind, int windowsKeyCode, int nativeKeyCode, char character, WebInputModifiers modifiers, bool isSystemKey) =>
            Events.Add($"key {kind} {windowsKeyCode}");
        public void SetFocus(bool focused) => Events.Add($"focus {focused}");
        public void Dispose() { }
    }
}
