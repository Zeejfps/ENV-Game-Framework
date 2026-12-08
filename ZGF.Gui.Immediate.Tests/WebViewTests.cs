using ZGF.Gui.Immediate.Widgets;
using ZGF.KeyboardModule;

namespace ZGF.Gui.Immediate.Tests;

public sealed class WebViewTests
{
    private readonly FakeWebViews _web = new();
    private readonly UiFrames _frames;
    private WebPage? _page;
    private bool _showPage = true;
    private WebViewSetup _setup = new();
    private float _scale = 1f;
    private float? _ratio;

    public WebViewTests() => _frames = new UiFrames(new DefaultUiState(), width: 400f, height: 300f, body: Body);

    private void Body(Ui ui)
    {
        using var screen = ui.Screen();
        _page ??= WebPage.Open(ui, _web, "https://example.com/", _setup);
        if (_showPage)
            ui.WebView("page", _page, new Box { Width = Sizing.Fixed(200f), Height = Sizing.Fixed(100f) }, _scale, _ratio);
        ui.Button("Elsewhere", id: "elsewhere");
    }

    private FakeWebView View => _web.View!;

    private UiRect Page => _frames.RectOf("page");

    private void ClickPage(float x, float y) => _frames.Click(Page.X + x, Page.Y + y);

    [Fact]
    public void Opening_a_page_navigates_its_view()
    {
        _frames.Frame();

        Assert.Equal("navigate https://example.com/", View.Events[0]);
    }

    [Fact]
    public void The_view_is_sized_to_the_element_in_device_pixels()
    {
        _frames.Canvas.DpiScale = 2f;
        _frames.Frame(2);

        Assert.Contains("resize 400x200@2", View.Events);
    }

    [Fact]
    public void A_scaled_page_lays_out_at_the_elements_size_over_the_scale_in_the_elements_own_pixels()
    {
        _scale = 0.5f;
        _frames.Canvas.DpiScale = 2f;
        _frames.Frame(2);

        // 400x200 device pixels, each CSS pixel taking one: a page 400 by 200 CSS pixels in a 200 by 100 element.
        Assert.Contains("resize 400x200@1", View.Events);
    }

    [Fact]
    public void A_scale_changing_sizes_the_view_again()
    {
        _frames.Frame(2);
        _scale = 0.5f;
        _frames.Frame(2);

        Assert.Equal(["resize 200x100@1", "resize 200x100@0.5"], View.Events.Where(e => e.StartsWith("resize", StringComparison.Ordinal)).ToArray());
    }

    [Fact]
    public void A_page_given_a_pixel_ratio_renders_at_it_whatever_size_it_shows_at()
    {
        _scale = 0.5f;
        _ratio = 1.5f;
        _frames.Canvas.DpiScale = 2f;
        _frames.Frame(2);

        // 400 by 200 CSS pixels, each rendered at one and a half: more pixels than the 200 by 100 element shows.
        Assert.Contains("resize 600x300@1.5", View.Events);
    }

    [Fact]
    public void A_frame_at_a_pixel_ratio_fills_the_element()
    {
        _scale = 0.5f;
        _ratio = 1.5f;
        _frames.Frame(2);
        _web.Sink!.OnPixels(600, 300, new byte[600 * 300 * 4]);
        _frames.Frame();

        var image = Assert.Single(_frames.Canvas.Images);
        Assert.Equal(Page.Width, image.Inputs.Position.Width);
        Assert.Equal(Page.Height, image.Inputs.Position.Height);
    }

    [Fact]
    public void A_frame_at_a_pixel_ratio_painted_before_a_resize_is_drawn_at_its_own_size()
    {
        _scale = 0.5f;
        _ratio = 1.5f;
        _frames.Frame(2);
        // Half the CSS width the page now has, at the same ratio: half the element.
        _web.Sink!.OnPixels(300, 300, new byte[300 * 300 * 4]);
        _frames.Frame();

        var drawn = _frames.ToUi(_frames.Canvas.Images.Single().Inputs.Position);
        Assert.Equal(Page.Width / 2f, drawn.Width);
        Assert.Equal(Page.Height, drawn.Height);
    }

    [Fact]
    public void A_click_on_a_scaled_page_reaches_it_where_it_shows()
    {
        _scale = 0.5f;
        _frames.Frame();
        ClickPage(10f, 20f);

        Assert.Equal(["move 20,40", "focus True", "down Left 1", "up Left"], View.Events.Where(IsPointerOrFocus).ToArray());
    }

    [Fact]
    public void A_popup_over_a_scaled_page_is_drawn_and_pressed_where_it_shows()
    {
        _scale = 0.5f;
        _frames.Frame();
        _web.Sink!.OnPixels(200, 100, new byte[200 * 100 * 4]);
        // The page is 400 by 200 CSS pixels: its popup is moved inside that, then shown at half its size.
        _web.Sink.OnPopup(WebPopup.Inside(new WebRect(350f, 170f, 80f, 60f), 400f, 200f));
        _web.Sink.OnPopupPixels(80, 60, new byte[80 * 60 * 4]);
        _frames.Frame();

        var drawn = _frames.ToUi(_frames.Canvas.Images[1].Inputs.Position);
        Assert.Equal(new UiRect(Page.X + 160f, Page.Y + 70f, 40f, 30f), drawn);

        ClickPage(165f, 75f);
        Assert.Contains("move 360,180", View.Events);
    }

    [Fact]
    public void A_placeholder_shows_until_the_first_frame_then_the_frame()
    {
        _frames.Frame(2);
        Assert.Empty(_frames.Canvas.Images);

        _web.Sink!.OnPixels(200, 100, new byte[200 * 100 * 4]);
        _frames.Frame();

        var image = Assert.Single(_frames.Canvas.Images);
        Assert.Equal(Page.Width, image.Inputs.Position.Width);
        Assert.Equal(Page.Height, image.Inputs.Position.Height);
    }

    [Fact]
    public void A_frame_painted_before_a_resize_is_drawn_at_its_own_size_over_the_background()
    {
        _setup = new WebViewSetup { Background = 0xFF0A0A0A };
        _frames.Frame(2);

        _web.Sink!.OnPixels(120, 60, new byte[120 * 60 * 4]);
        _frames.Frame();

        var page = Page;
        var image = _frames.ToUi(Assert.Single(_frames.Canvas.Images).Inputs.Position);
        Assert.Equal(new UiRect(page.X, page.Y, 120f, 60f), image);
        Assert.Equal(0xFF0A0A0Au, PlaceholderColor());
    }

    private uint PlaceholderColor()
    {
        var page = Page;
        return _frames.Canvas.Rects
            .Single(r => r.Inputs.Position.Width == page.Width && r.Inputs.Position.Height == page.Height && r.Inputs.Style.BackgroundColor != 0u)
            .Inputs.Style.BackgroundColor;
    }

    [Fact]
    public void Before_its_first_frame_a_page_shows_the_background_its_view_was_set_up_with()
    {
        _setup = new WebViewSetup { Background = 0xFF0A0A0A };

        _frames.Frame(2);

        Assert.Equal(0xFF0A0A0Au, PlaceholderColor());
    }

    [Fact]
    public void A_views_background_is_opaque_whatever_alpha_it_was_given()
    {
        _setup = new WebViewSetup { Background = 0x000A0A0A };

        _frames.Frame(2);

        Assert.Equal(0xFF0A0A0Au, PlaceholderColor());
    }

    [Fact]
    public void A_view_set_up_with_no_background_starts_white_as_a_browser_does()
    {
        _frames.Frame(2);

        Assert.Equal(0xFFFFFFFFu, PlaceholderColor());
    }

    [Fact]
    public void The_latest_frame_can_be_drawn_as_a_picture_once_there_is_one()
    {
        _frames.Frame();
        Assert.Null(_page!.FrameImageId);

        _web.Sink!.OnPixels(2, 2, new byte[16]);

        Assert.NotNull(_page.FrameImageId);
        Assert.Contains(_page.FrameImageId, _frames.Canvas.ImageIds);
    }

    [Fact]
    public void A_click_reaches_the_page_where_it_landed_and_focuses_it()
    {
        _frames.Frame();
        ClickPage(10f, 20f);

        Assert.Equal(["move 10,20", "focus True", "down Left 1", "up Left"], View.Events.Where(IsPointerOrFocus).ToArray());
    }

    [Fact]
    public void Keys_and_text_reach_a_focused_page_down_then_text_then_up()
    {
        _frames.Frame();
        ClickPage(10f, 10f);
        View.Events.Clear();

        _frames.Key(KeyboardKey.A).Type("a").ReleaseKey(KeyboardKey.A).Frame();

        Assert.Equal(["key RawKeyDown 65", "key Char 97", "key KeyUp 65"], View.Events.Where(IsKey).ToArray());
    }

    [Fact]
    public void Keys_carry_the_native_code_a_page_reads_their_physical_key_from()
    {
        _frames.Frame();
        ClickPage(10f, 10f);
        View.NativeKeyCodes.Clear();

        _frames.Key(KeyboardKey.W).Key(KeyboardKey.UpArrow).Key(KeyboardKey.Space).Frame();

        int[] expected = OperatingSystem.IsMacOS() ? [0x0D, 0x7E, 0x31]
            : OperatingSystem.IsLinux() ? [25, 111, 65]
            : [0x11, 0xE048, 0x39];
        Assert.Equal(expected, View.NativeKeyCodes);
    }

    [Fact]
    public void An_unfocused_page_gets_no_keys()
    {
        _frames.Frame();

        _frames.Key(KeyboardKey.A).Type("a").ReleaseKey(KeyboardKey.A).Frame();

        Assert.DoesNotContain(View.Events, IsKey);
    }

    [Fact]
    public void Tab_stays_with_the_page()
    {
        _frames.Frame();
        ClickPage(10f, 10f);

        _frames.Key(KeyboardKey.Tab).Frame().ReleaseKey(KeyboardKey.Tab).Frame(2);

        Assert.Contains("key RawKeyDown 9", View.Events);
        Assert.Contains("key KeyUp 9", View.Events);
        Assert.DoesNotContain("focus False", View.Events);
    }

    [Fact]
    public void Focus_moving_away_releases_the_keys_still_held()
    {
        _frames.Frame();
        ClickPage(10f, 10f);
        _frames.Key(KeyboardKey.W).Frame();
        View.Events.Clear();

        _frames.ClickOn("elsewhere");

        Assert.Equal(["key KeyUp 87", "focus False"], View.Events.Where(e => IsKey(e) || e.StartsWith("focus")).ToArray());
    }

    [Fact]
    public void The_pointer_leaving_the_page_is_told_once()
    {
        _frames.Frame();
        _frames.MovePointer(Page).Frame(2);
        _frames.MovePointer(-50f, -50f).Frame(3);

        Assert.Single(View.Events, e => e == "leave");
    }

    [Fact]
    public void A_locked_pointer_leaves_the_page_and_reaches_it_no_more()
    {
        _frames.Frame();
        _frames.MovePointer(Page).Frame(2);
        View.Events.Clear();

        _frames.LockPointer(true).MovePointer(Page.X + 30f, Page.Y + 30f).Press().Frame().Release().Frame();

        Assert.Equal(["leave"], View.Events.Where(e => e is "leave" || e.StartsWith("move") || e.StartsWith("down") || e.StartsWith("up")).ToArray());
    }

    [Fact]
    public void The_wheel_over_the_page_scrolls_it()
    {
        _frames.Frame();
        _frames.MovePointer(Page).Frame(2);

        _frames.Wheel(-1).Frame();

        Assert.Contains("wheel 0,-40", View.Events);
    }

    [Fact]
    public void The_page_keeps_running_while_not_shown_and_closes_when_disposed()
    {
        _frames.Frame();
        _web.Sink!.OnPixels(2, 2, new byte[16]);
        _showPage = false;
        _frames.Frame(3);
        Assert.False(View.Disposed);

        _page!.Dispose();

        Assert.True(View.Disposed);
        Assert.Empty(_frames.Canvas.ImageIds);
    }

    [Fact]
    public void A_popup_is_drawn_over_the_frame_where_it_is_shown_once_it_has_a_frame_and_goes_once_hidden()
    {
        _frames.Frame();
        _web.Sink!.OnPixels(200, 100, new byte[200 * 100 * 4]);
        var popup = WebPopup.Inside(new WebRect(150f, 70f, 80f, 60f), 200f, 100f);
        _web.Sink.OnPopup(popup);
        _frames.Frame();
        Assert.Single(_frames.Canvas.Images);

        _web.Sink.OnPopupPixels(80, 60, new byte[80 * 60 * 4]);
        _frames.Frame();

        Assert.Equal(2, _frames.Canvas.Images.Count);
        var drawn = _frames.ToUi(_frames.Canvas.Images[1].Inputs.Position);
        Assert.Equal(new UiRect(Page.X + 120f, Page.Y + 40f, 80f, 60f), drawn);

        _web.Sink.OnPopup(null);
        _frames.Frame();
        Assert.Single(_frames.Canvas.Images);
        Assert.False(_page!.PopupShown);
    }

    [Fact]
    public void A_press_on_a_popup_moved_inside_the_view_reaches_it_where_the_page_placed_it()
    {
        _frames.Frame();
        _web.Sink!.OnPixels(200, 100, new byte[200 * 100 * 4]);
        _web.Sink.OnPopup(WebPopup.Inside(new WebRect(150f, 70f, 80f, 60f), 200f, 100f));
        _web.Sink.OnPopupPixels(80, 60, new byte[80 * 60 * 4]);
        _frames.Frame();

        ClickPage(130f, 50f);

        Assert.Contains("move 160,80", View.Events);
    }

    [Fact]
    public void The_page_says_whether_a_field_has_focus_as_its_view_tells_it()
    {
        _frames.Frame();
        Assert.IsType<WebEditableFocus.None>(_page!.EditableFocus);

        View.Focus(new WebEditableFocus.Field(null, MultiLine: false));

        Assert.Equal(new WebEditableFocus.Field(null, false), _page.EditableFocus);
    }

    [Fact]
    public void Text_typed_on_a_keyboard_reaches_the_page_as_its_own_keys_and_focuses_its_view()
    {
        _frames.Frame();

        _page!.Type([new TextEdit.Type("a")]);

        Assert.Equal(["focus True", "key RawKeyDown 65", "key Char 97", "key KeyUp 65"],
            View.Events.Where(e => IsKey(e) || e.StartsWith("focus")).ToArray());
    }

    [Fact]
    public void The_pad_moves_through_a_pages_controls_by_tab_and_presses_with_space()
    {
        _frames.Frame();
        var keyboard = false;
        _frames.Body = ui =>
        {
            keyboard |= ui.Follow(_page!, new ZGF.Geometry.PointF(100f, 50f));
            Body(ui);
        };
        ClickPage(10f, 10f);
        View.Events.Clear();

        _frames.TapGamepad(ZGF.Desktop.GamepadButton.DpadDown).Frame();
        _frames.TapGamepad(ZGF.Desktop.GamepadButton.A).Frame();
        Assert.Equal(["key RawKeyDown 9", "key KeyUp 9", "key RawKeyDown 32", "key Char 32", "key KeyUp 32"],
            View.Events.Where(IsKey).ToArray());
        Assert.False(keyboard);

        View.Focus(new WebEditableFocus.Field(null, false));
        _frames.TapGamepad(ZGF.Desktop.GamepadButton.A).Frame();
        Assert.True(keyboard);
    }

    private static bool IsKey(string e) => e.StartsWith("key ");

    private static bool IsPointerOrFocus(string e) => e.StartsWith("move") || e.StartsWith("down") || e.StartsWith("up") || e.StartsWith("focus");

    private sealed class FakeWebViews : IWebViewFactory
    {
        public FakeWebView? View { get; private set; }
        public IWebViewFrameSink? Sink { get; private set; }

        public IWebView Create(IWebViewFrameSink frames, WebViewSetup setup)
        {
            Sink = frames;
            View = new FakeWebView();
            return View;
        }
    }

    private sealed class FakeWebView : IWebView
    {
        public List<string> Events { get; } = new();
        public bool Disposed { get; private set; }

        public event Action<string>? MessageReceived { add { } remove { } }
        public event Action<string>? TitleChanged { add { } remove { } }
        public event Action<string>? UrlChanged { add { } remove { } }
        public event Action<string>? WindowRequested { add { } remove { } }
        public event Action<WebCursor>? CursorChanged { add { } remove { } }
        public event Action<WebEditableFocus>? EditableFocusChanged;

        public void Focus(WebEditableFocus focus) => EditableFocusChanged?.Invoke(focus);

        public void Navigate(string url) => Events.Add($"navigate {url}");
        public void LoadHtml(string html, string baseUrl = "about:blank") => Events.Add("html");
        public void GoBack() { }
        public void GoForward() { }
        public void Reload() { }
        public void Emulate(WebDeviceEmulation? device) => Events.Add($"emulate {device?.Kind}");
        public void SetAudioMuted(bool muted) => Events.Add($"muted {muted}");
        public void ExecuteScript(string js) { }
        public void PostMessage(string json) { }
        public void Resize(int widthPx, int heightPx, float dpiScale) => Events.Add($"resize {widthPx}x{heightPx}@{dpiScale}");
        public void SendMouseMove(float x, float y, WebInputModifiers modifiers) => Events.Add($"move {x},{y}");
        public void SendMouseLeave() => Events.Add("leave");
        public void SendMouseButton(float x, float y, WebMouseButton button, bool pressed, int clickCount, WebInputModifiers modifiers) =>
            Events.Add(pressed ? $"down {button} {clickCount}" : $"up {button}");
        public void SendMouseWheel(float x, float y, float deltaX, float deltaY, WebInputModifiers modifiers) => Events.Add($"wheel {deltaX},{deltaY}");
        public List<int> NativeKeyCodes { get; } = new();

        public void SendKey(WebKeyEventKind kind, int windowsKeyCode, int nativeKeyCode, char character, WebInputModifiers modifiers, bool isSystemKey)
        {
            Events.Add($"key {kind} {windowsKeyCode}");
            NativeKeyCodes.Add(nativeKeyCode);
        }
        public void SetFocus(bool focused) => Events.Add($"focus {focused}");
        public void Dispose() => Disposed = true;
    }
}
