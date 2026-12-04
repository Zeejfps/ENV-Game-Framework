using ZGF.Desktop;
using ZGF.Gui.Immediate.Widgets;
using ZGF.KeyboardModule;

namespace ZGF.Gui.Immediate.Tests;

/// <summary>Where a page's popup is drawn, which field has focus across a page's frames, and what the pad and an on-screen
/// keyboard send a page.</summary>
public sealed class WebPageInputTests
{
    [Fact]
    public void A_popup_running_past_the_right_and_bottom_is_moved_back_inside_the_view()
    {
        var popup = WebPopup.Inside(new WebRect(150f, 70f, 80f, 60f), 200f, 100f);

        Assert.Equal(new WebRect(120f, 40f, 80f, 60f), popup.Shown);
        Assert.Equal(new WebRect(150f, 70f, 80f, 60f), popup.Placed);
    }

    [Fact]
    public void A_popup_inside_the_view_stays_where_it_was_placed_and_one_larger_keeps_its_top_left_in_it()
    {
        Assert.Equal(new WebRect(10f, 10f, 50f, 50f), WebPopup.Inside(new WebRect(10f, 10f, 50f, 50f), 200f, 100f).Shown);
        Assert.Equal(new WebRect(0f, 0f, 300f, 300f), WebPopup.Inside(new WebRect(20f, 20f, 300f, 300f), 200f, 100f).Shown);
        Assert.Equal(new WebRect(0f, 0f, 30f, 30f), WebPopup.Inside(new WebRect(-5f, -8f, 30f, 30f), 200f, 100f).Shown);
    }

    [Fact]
    public void A_point_on_a_moved_popup_reaches_the_page_where_the_popup_was_placed_and_any_other_point_is_itself()
    {
        var popup = WebPopup.Inside(new WebRect(150f, 70f, 80f, 60f), 200f, 100f);

        Assert.Equal((160f, 80f), popup.ToPage(130f, 50f));
        Assert.Equal((10f, 10f), popup.ToPage(10f, 10f));
    }

    [Fact]
    public void A_field_focused_in_a_frame_is_the_pages_and_a_late_word_from_the_frame_focus_left_does_not_clear_it()
    {
        var tracker = new EditableFocusTracker();
        var card = new WebEditableFocus.Field(null, MultiLine: false);

        Assert.True(tracker.Report("top", new WebEditableFocus.Field(new WebRect(1f, 2f, 3f, 4f), false), at: 10));
        Assert.True(tracker.Report("stripe", card, at: 20));
        Assert.False(tracker.Report("top", new WebEditableFocus.None(), at: 15));
        Assert.Equal(card, tracker.Current);

        Assert.True(tracker.Report("stripe", new WebEditableFocus.None(), at: 30));
        Assert.IsType<WebEditableFocus.None>(tracker.Current);
    }

    [Fact]
    public void Each_field_focused_is_told_though_it_looks_like_the_last_and_a_new_page_clears_the_field()
    {
        var tracker = new EditableFocusTracker();
        var field = new WebEditableFocus.Field(null, false);

        Assert.True(tracker.Report("a", field, at: 1));
        Assert.True(tracker.Report("a", field, at: 2));
        Assert.True(tracker.Reset(at: 3));
        Assert.False(tracker.Reset(at: 4));
        Assert.False(tracker.Report("a", new WebEditableFocus.None(), at: 5));
    }

    [Fact]
    public void A_late_word_from_the_frame_focus_left_that_it_gained_a_field_is_dropped_and_its_late_none_with_it()
    {
        var tracker = new EditableFocusTracker();
        var b = new WebEditableFocus.Field(null, false);

        // Focus went from A to B: B's report came first, then A's own, older, that it gained one, then that it lost it.
        Assert.True(tracker.Report("b", b, at: 20));
        Assert.False(tracker.Report("a", new WebEditableFocus.Field(new WebRect(0f, 0f, 1f, 1f), false), at: 10));
        Assert.False(tracker.Report("a", new WebEditableFocus.None(), at: 15));

        Assert.Equal(b, tracker.Current);
    }

    [Fact]
    public void Reports_from_before_the_page_was_replaced_are_dropped()
    {
        var tracker = new EditableFocusTracker();

        tracker.Reset(at: 100);

        Assert.False(tracker.Report("old", new WebEditableFocus.Field(null, false), at: 90));
        Assert.IsType<WebEditableFocus.None>(tracker.Current);
        Assert.True(tracker.Report("new", new WebEditableFocus.Field(null, false), at: 110));
    }

    [Fact]
    public void The_pad_moves_by_tab_presses_with_space_and_asks_for_the_keyboard_on_a_field()
    {
        Assert.Equal(("Tab", false), Pressed(WebPagePad.Of(GamepadButton.DpadDown, WebPadState.Page)));
        Assert.Equal(("Tab", true), Pressed(WebPagePad.Of(GamepadButton.DpadUp, WebPadState.Field)));
        Assert.Equal(("Space", false), Pressed(WebPagePad.Of(GamepadButton.A, WebPadState.Page)));
        Assert.IsType<WebPadAction.OpenKeyboard>(WebPagePad.Of(GamepadButton.A, WebPadState.Field));
        Assert.Null(WebPagePad.Of(GamepadButton.B, WebPadState.Page));
    }

    [Fact]
    public void Over_an_open_popup_the_pad_moves_by_the_arrows_picks_with_enter_and_closes_with_escape()
    {
        Assert.Equal(("DownArrow", false), Pressed(WebPagePad.Of(GamepadButton.DpadDown, WebPadState.Popup)));
        Assert.Equal(("Enter", false), Pressed(WebPagePad.Of(GamepadButton.A, WebPadState.Popup)));
        Assert.Equal(("Escape", false), Pressed(WebPagePad.Of(GamepadButton.B, WebPadState.Popup)));
        Assert.Null(WebPagePad.Of(GamepadButton.DpadLeft, WebPadState.Popup));
    }

    private static (string Keys, bool Shift)? Pressed(WebPadAction? action) =>
        action is WebPadAction.Keys keys ? (string.Join(",", keys.Pressed), keys.Shift) : null;

    [Fact]
    public void A_letter_typed_goes_down_types_and_comes_up_as_its_key_a_capital_with_Shift()
    {
        var keys = WebTyping.KeysOf(new TextEdit.Type("aB"));

        Assert.Equal(
        [
            WebKeyEventKind.RawKeyDown, WebKeyEventKind.Char, WebKeyEventKind.KeyUp,
            WebKeyEventKind.RawKeyDown, WebKeyEventKind.Char, WebKeyEventKind.KeyUp,
        ], keys.Select(key => key.Kind));
        Assert.Equal('a', keys[1].Character);
        Assert.Equal(WebKeys.VirtualKeyOf(KeyboardKey.B), keys[3].WindowsKeyCode);
        Assert.Equal(WebInputModifiers.Shift, keys[4].Modifiers);
    }

    [Fact]
    public void A_character_no_key_types_is_typed_as_text_alone()
    {
        var keys = WebTyping.KeysOf(new TextEdit.Type("ñ!"));

        Assert.All(keys, key => Assert.Equal(WebKeyEventKind.Char, key.Kind));
        Assert.Equal("ñ!", new string(keys.Select(key => key.Character).ToArray()));
    }

    [Fact]
    public void Enter_pressed_also_types_a_lines_end_and_Backspace_types_nothing()
    {
        var enter = WebTyping.KeysOf(new TextEdit.Press(new KeyStroke(KeyboardKey.Enter, false, KeyModifiers.None)));
        var backspace = WebTyping.KeysOf(new TextEdit.Press(new KeyStroke(KeyboardKey.Backspace, false, KeyModifiers.None)));

        Assert.Contains(enter, key => key.Kind == WebKeyEventKind.Char && key.Character == '\r');
        Assert.Equal([WebKeyEventKind.RawKeyDown, WebKeyEventKind.KeyUp], backspace.Select(key => key.Kind));
    }

    [Fact]
    public void Without_enter_drops_every_enter_pressed_and_keeps_the_rest()
    {
        IReadOnlyList<TextEdit> edits =
        [
            new TextEdit.Type("4242"),
            new TextEdit.Press(new KeyStroke(KeyboardKey.Enter, false, KeyModifiers.None)),
            new TextEdit.Press(new KeyStroke(KeyboardKey.Enter, false, KeyModifiers.Shift)),
            new TextEdit.Press(new KeyStroke(KeyboardKey.Backspace, false, KeyModifiers.None)),
        ];

        var kept = WebTyping.WithoutEnter(edits);

        Assert.Equal([edits[0], edits[3]], kept);
    }
}
