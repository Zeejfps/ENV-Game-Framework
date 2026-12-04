using ZGF.Desktop;
using ZGF.Gui.Immediate.Testing;
using ZGF.Gui.Immediate.Widgets;
using ZGF.KeyboardModule;

namespace ZGF.Gui.Immediate.Tests;

public sealed class TextEntryTests
{
    private static readonly KeyboardWords Words = new("Space", "Shift", "Delete", "Done", "Search", "Enter", "Type", "Close",
        "Caret back", "Caret forward", "Letters", "Symbols", "Accents");

    private readonly UiFrames _frames;
    private readonly BuiltInKeyboard _keyboard = new(Words, new KeyboardLook(KeyHeight: 40f, FontSize: 16f, Gap: 6f, Padding: 8f, MaxWidth: 1000f));
    private ITextEntry? _entry;
    private string _text = "";
    private int? _max;
    private TextEntryKind _kind = TextEntryKind.SingleLine;
    private string? _language = "en";
    private bool _fieldShown = true;
    private float _fieldTop = 20f;
    private int _submits;
    private int _ask;
    private bool _wantedTextAtStart;

    public TextEntryTests()
    {
        _entry = _keyboard;
        _frames = new UiFrames(new DefaultUiState(), width: 1280f, height: 800f, body: ui =>
        {
            ui.UsualHintLabels = new UsualHintLabels("Select", "Back", "Options", "Type");
            ui.TextEntry = _entry;
            _wantedTextAtStart = ui.WantsTextInput;
            ui.TextLanguage = _language;
            if (_ask > 0)
            {
                _ask--;
                ui.AskTextEntry(ui.GetId("field"));
            }
            using (ui.Column(new Box { Width = Sizing.Grow(), Height = Sizing.Grow(), Padding = new Spacing(20f, _fieldTop, 20f, 0f), Gap = 10f }))
            {
                if (_fieldShown && ui.TextField("field", ref _text, width: 300f, entryKind: _kind, maxLength: _max))
                    _submits++;
                ui.Button("other", width: 100f);
            }
        });
        _frames.Frame();
    }

    private int FieldId => _frames.Frame(ui => ui.GetId("field"));

    private bool Entering => _frames.Frame(ui => ui.IsEnteringText);

    private bool FieldHasFocus() => _frames.Frame(ui => ui.HasFocus(ui.GetId("field")));

    private int FocusedKey(int row, int column) => _frames.Frame(ui => BuiltInKeyboard.KeyId(ui, row, column));

    private bool KeyHasFocus(int row, int column)
    {
        var id = FocusedKey(row, column);
        return _frames.Frame(ui => ui.HasFocus(id));
    }

    private UiFrames Tap(GamepadButton button) => _frames.TapGamepad(button).Frame(2);

    /// <summary>Focuses the field with the d-pad and opens the keyboard on it with A.</summary>
    private void Open()
    {
        Tap(GamepadButton.DpadDown);
        Assert.True(FieldHasFocus());
        Tap(GamepadButton.A);
        Assert.True(Entering);
    }

    private void ClickKey(string label) => _frames.ClickOn(Selector.OfRole(SemanticRole.Button, label)).Frame(2);

    [Fact]
    public void A_on_the_field_with_the_pad_opens_the_keyboard_with_its_first_letter_focused()
    {
        Open();

        Assert.True(_frames.Drew("q"));
        Assert.True(KeyHasFocus(1, 0));
        Assert.Equal("", _text);
    }

    [Fact]
    public void Focus_taken_off_the_keys_by_what_is_under_them_comes_back_to_a_key_while_the_pad_is_in_use()
    {
        Open();
        _frames.Frame(ui => ui.Focus(ui.GetId("other"), takesText: false));
        _frames.Frame(2);

        Assert.True(KeyHasFocus(1, 0));
    }

    [Fact]
    public void A_click_or_touch_on_the_field_opens_the_keyboard_and_a_hardware_keyboard_still_types_into_it()
    {
        _frames.ClickOn("field").Frame();
        Assert.True(Entering);

        _frames.Type("hi").Frame(2);
        Assert.Equal("hi", _text);
    }

    [Fact]
    public void Without_an_entry_a_click_takes_focus_for_the_hardware_keyboard()
    {
        _entry = null;
        _frames.Frame();
        _frames.ClickOn("field").Frame();
        _frames.Type("hi").Frame();

        Assert.False(Entering);
        Assert.Equal("hi", _text);
        Assert.True(_frames.WantsTextInput);
    }

    [Fact]
    public void A_field_focused_by_the_pointer_takes_no_keys_from_the_frame_the_pad_is_used_before_it_is_drawn()
    {
        _frames.ClickOn("field").Frame();
        _frames.Click(1200f, 30f).Frame(2);
        Assert.False(Entering);
        Assert.True(FieldHasFocus());
        Assert.True(_frames.WantsTextInput);

        _frames.PressGamepad(GamepadButton.Y).Frame();

        Assert.False(_wantedTextAtStart);
        Assert.False(_frames.WantsTextInput);
    }

    [Fact]
    public void It_keeps_inside_its_side_insets()
    {
        _keyboard.Look = _keyboard.Look with { SideInset = 200f, MaxWidth = 5000f };
        Open();

        Assert.True(_frames.RectOf(ui => BuiltInKeyboard.KeyId(ui, 0, 0)).X >= 200f);
        Assert.True(_frames.RectOf(ui => BuiltInKeyboard.KeyId(ui, 0, 10)).Right <= 1080f);
    }

    [Fact]
    public void An_inline_edit_typed_into_through_the_keyboard_stays_editing_and_commits_what_it_sent()
    {
        var text = "old";
        var begin = true;
        var result = InlineEditResult.Editing;
        var frames = new UiFrames(new DefaultUiState(), width: 1280f, height: 800f, body: ui =>
        {
            ui.TextEntry = _keyboard;
            using (ui.Column(new Box { Padding = new Spacing(20f) }))
            {
                if (result == InlineEditResult.Editing)
                    result = ui.InlineEdit("rename", ref text, begin, width: 300f);
            }
            begin = false;
        });
        frames.Frame(2);
        frames.TapGamepad(GamepadButton.A).Frame(2);
        Assert.True(frames.Frame(ui => ui.IsEnteringText));

        frames.ClickOn(Selector.OfRole(SemanticRole.Button, "n")).Frame(2);
        Assert.Equal(InlineEditResult.Editing, result);
        frames.ClickOn(Selector.OfRole(SemanticRole.Button, "e")).Frame(2);
        frames.TapGamepad(GamepadButton.Menu).Frame(2);

        Assert.Equal(InlineEditResult.Committed, result);
        Assert.Equal("ne", text);
    }

    [Fact]
    public void A_line_break_is_held_to_the_limit_from_the_keyboard_and_a_hardware_one()
    {
        var text = "abc";
        ITextEntry? entry = null;
        var frames = new UiFrames(new DefaultUiState(), width: 1280f, height: 800f, body: ui =>
        {
            ui.TextEntry = entry;
            using (ui.Column(new Box { Padding = new Spacing(20f) }))
                ui.TextArea("area", ref text, width: 300f, submitOnEnter: false, maxLength: 3);
        });
        frames.Frame();
        frames.ClickOn("area").Frame();
        frames.Key(KeyboardKey.End).Frame();
        frames.Key(KeyboardKey.Enter, KeyModifiers.Shift).Frame();
        frames.Key(KeyboardKey.Enter).Frame();
        Assert.Equal("abc", text);

        entry = _keyboard;
        // Long enough after the first click not to make a double click, which would select the text.
        frames.Wait(1);
        frames.ClickOn("area").Frame(2);
        Assert.True(frames.Frame(ui => ui.IsEnteringText));
        frames.ClickOn(Selector.OfRole(SemanticRole.Button, "Enter")).Frame(2);

        Assert.Equal("abc", text);
    }

    [Fact]
    public void Without_an_entry_the_pad_focused_field_takes_text_and_A_opens_nothing()
    {
        _entry = null;
        Tap(GamepadButton.DpadDown);
        Tap(GamepadButton.A);

        Assert.False(Entering);
        Assert.True(_frames.WantsTextInput);
    }

    [Fact]
    public void A_on_the_focused_field_is_hinted_as_typing_into_it()
    {
        Tap(GamepadButton.DpadDown);

        Assert.Contains(new GamepadHint(GamepadButton.A, "Type"), _frames.Frame(ui => ui.Hints.ToArray()));
        Assert.False(_frames.WantsTextInput);
    }

    [Fact]
    public void Keys_pressed_with_A_type_into_the_field_and_the_d_pad_moves_among_them()
    {
        Open();
        Tap(GamepadButton.A);
        Tap(GamepadButton.DpadRight);
        Tap(GamepadButton.A);

        Assert.Equal("qw", _text);
        Assert.True(KeyHasFocus(1, 1));
    }

    [Fact]
    public void X_deletes_Y_types_a_space_and_the_bumpers_move_the_caret()
    {
        Open();
        ClickKey("a");
        ClickKey("b");
        Tap(GamepadButton.Y);
        Assert.Equal("ab ", _text);

        Tap(GamepadButton.X);
        Tap(GamepadButton.LeftBumper);
        ClickKey("c");
        Assert.Equal("acb", _text);

        Tap(GamepadButton.RightBumper);
        Tap(GamepadButton.X);
        Assert.Equal("ac", _text);
    }

    [Fact]
    public void The_keys_backspace_and_caret_keys_edit_as_the_buttons_do()
    {
        Open();
        ClickKey("x");
        ClickKey("y");
        ClickKey("←");
        ClickKey("z");
        ClickKey("Delete");

        Assert.Equal("xy", _text);
    }

    [Fact]
    public void Shift_capitalizes_one_letter_and_pressed_twice_every_letter_until_pressed_again()
    {
        Open();
        Tap(GamepadButton.LeftTrigger);
        ClickKey("A");
        ClickKey("b");
        Assert.Equal("Ab", _text);

        Tap(GamepadButton.LeftTrigger);
        Tap(GamepadButton.LeftTrigger);
        ClickKey("C");
        ClickKey("D");
        Tap(GamepadButton.LeftTrigger);
        ClickKey("e");

        Assert.Equal("AbCDe", _text);
    }

    [Fact]
    public void A_name_starts_with_a_capital()
    {
        _kind = TextEntryKind.Name;
        Open();
        ClickKey("M");
        ClickKey("a");

        Assert.Equal("Ma", _text);
    }

    [Fact]
    public void RT_and_the_layer_keys_show_symbols_and_accents_where_the_letters_were()
    {
        Open();
        Tap(GamepadButton.RightTrigger);
        Assert.True(_frames.Drew("!"));
        Assert.True(KeyHasFocus(1, 0));
        Tap(GamepadButton.A);
        Assert.Equal("!", _text);

        Tap(GamepadButton.RightTrigger);
        ClickKey("á");
        Tap(GamepadButton.LeftTrigger);
        ClickKey("Ñ");
        ClickKey("ABC");
        ClickKey("e");

        Assert.Equal("!áÑe", _text);
    }

    [Fact]
    public void Spanish_has_ñ_beside_l_and_English_an_apostrophe()
    {
        Open();
        Assert.False(_frames.Drew("ñ"));
        Assert.True(_frames.Drew("'"));

        _language = "es-MX";
        _frames.Frame();
        ClickKey("ñ");

        Assert.Equal("ñ", _text);
    }

    [Fact]
    public void Typing_stops_at_the_fields_limit()
    {
        _max = 2;
        Open();
        ClickKey("a");
        ClickKey("b");
        ClickKey("c");
        Tap(GamepadButton.Y);

        Assert.Equal("ab", _text);
    }

    [Fact]
    public void Menu_submits_the_line_closes_the_keyboard_and_gives_focus_back_to_the_field()
    {
        Open();
        ClickKey("a");
        Tap(GamepadButton.Menu);

        Assert.False(Entering);
        Assert.Equal(1, _submits);
        Assert.Equal("a", _text);
        Assert.False(_frames.Drew("q"));
        Assert.True(FieldHasFocus());
    }

    [Fact]
    public void The_done_key_of_a_search_says_Search_and_submits()
    {
        _kind = TextEntryKind.Search;
        Open();
        ClickKey("Search");

        Assert.Equal(1, _submits);
        Assert.False(Entering);
    }

    [Fact]
    public void B_closes_keeping_what_was_typed_without_submitting_and_A_opens_it_again()
    {
        Open();
        ClickKey("a");
        Tap(GamepadButton.B);

        Assert.False(Entering);
        Assert.Equal("a", _text);
        Assert.Equal(0, _submits);
        Assert.True(FieldHasFocus());

        Tap(GamepadButton.A);
        Assert.True(Entering);
    }

    [Fact]
    public void A_press_outside_the_keyboard_closes_it()
    {
        Open();
        _frames.Click(1200f, 30f).Frame(2);

        Assert.False(Entering);
    }

    [Fact]
    public void Moving_focus_across_the_keyboard_never_reaches_the_page_or_moves_the_field()
    {
        Open();
        for (var i = 0; i < 6; i++)
            Tap(GamepadButton.DpadUp);
        Tap(GamepadButton.DpadDown);

        Assert.True(Entering);
        Assert.False(_frames.Frame(ui => ui.HasFocus(ui.GetId("other"))));
        ClickKey("z");
        Assert.Equal("z", _text);

        Tap(GamepadButton.B);
        Assert.True(FieldHasFocus());
    }

    [Fact]
    public void While_it_shows_the_footer_hints_are_the_keyboards()
    {
        Open();

        var hints = _frames.Frame(ui => ui.Hints.ToArray());
        Assert.Contains(new GamepadHint(GamepadButton.B, "Close"), hints);
        Assert.Contains(new GamepadHint(GamepadButton.X, "Delete"), hints);
        Assert.Contains(new GamepadHint(GamepadButton.Y, "Space"), hints);
        Assert.Contains(new GamepadHint(GamepadButton.RightTrigger, "Symbols"), hints);
        Assert.Contains(new GamepadHint(GamepadButton.Menu, "Done"), hints);
    }

    [Fact]
    public void A_hardware_keyboard_still_types_into_the_field_while_it_shows()
    {
        Open();
        _frames.Type("ok").Frame(2);
        _frames.Key(KeyboardKey.Backspace).Frame(2);

        Assert.Equal("o", _text);
        Assert.True(Entering);

        _frames.Key(KeyboardKey.Escape).Frame(2);
        Assert.False(Entering);
    }

    [Fact]
    public void The_app_asking_opens_the_keyboard_on_the_field_and_without_an_entry_focuses_it_for_the_keyboard()
    {
        _ask = 1;
        _frames.Frame(2);
        Assert.True(Entering);
        Tap(GamepadButton.B);
        Assert.True(FieldHasFocus());

        _entry = null;
        _frames.Frame();
        _ask = 1;
        _frames.Frame(2);
        Assert.False(Entering);
        Assert.True(_frames.WantsTextInput);
    }

    [Fact]
    public void A_field_no_longer_drawn_ends_its_entry()
    {
        Open();
        _fieldShown = false;
        _frames.Frame(2);

        Assert.False(Entering);
        Assert.False(_frames.Drew("q"));
    }

    [Fact]
    public void A_field_the_keyboard_would_cover_is_shown_above_it()
    {
        _fieldTop = 700f;
        _text = "hello";
        Open();

        Assert.Equal(2, _frames.TextRects().Count(t => t.Text == "hello"));
    }

    [Fact]
    public void It_leaves_its_bottom_inset_in_sight()
    {
        _keyboard.Look = _keyboard.Look with { BottomInset = 100f };
        Open();

        Assert.True(_frames.TextRect("Space").Bottom < 700f);
    }

    [Fact]
    public void An_entry_that_replaces_the_text_submits_what_it_hands_back_or_leaves_the_field_on_a_cancel()
    {
        var replacing = new Replacing();
        _entry = replacing;
        _text = "old";
        Open();

        replacing.Next = new TextEntryStep.Submitted("new text");
        _frames.Frame(2);
        Assert.Equal("new text", _text);
        Assert.Equal(1, _submits);
        Assert.False(Entering);

        Tap(GamepadButton.A);
        Assert.True(Entering);
        replacing.Next = TextEntryStep.Cancelled.Instance;
        _frames.Frame(2);
        Assert.Equal("new text", _text);
        Assert.Equal(1, _submits);
        Assert.False(Entering);
    }

    [Fact]
    public void An_entry_replacing_the_text_is_held_to_the_fields_limit()
    {
        var replacing = new Replacing();
        _entry = replacing;
        _max = 3;
        Open();
        replacing.Next = new TextEntryStep.Submitted("abcdef");
        _frames.Frame(2);

        Assert.Equal("abc", _text);
    }

    [Fact]
    public void An_entry_that_cannot_begin_leaves_the_field_taking_keys()
    {
        _entry = new Replacing { Available = false };
        Tap(GamepadButton.DpadDown);
        Tap(GamepadButton.A);

        Assert.False(Entering);
        Assert.True(_frames.WantsTextInput);
    }

    [Fact]
    public void Every_row_of_every_layer_is_eleven_units_and_the_layers_share_one_shape()
    {
        foreach (var layout in new[] { KeyboardLayout.English, KeyboardLayout.Spanish })
        {
            foreach (var layer in Enum.GetValues<KeyboardLayer>())
            {
                var rows = layout.Rows(layer);
                Assert.All(rows, row => Assert.Equal(KeyboardLayout.RowUnits, row.Sum(key => key.Width)));
                Assert.Equal(layout.Letters.Select(row => row.Length), rows.Select(row => row.Length));
            }
        }
        Assert.Same(KeyboardLayout.Spanish, KeyboardLayout.For("es"));
        Assert.Same(KeyboardLayout.English, KeyboardLayout.For("en-US"));
        Assert.Same(KeyboardLayout.English, KeyboardLayout.For(null));
    }

    [Fact]
    public void In_a_text_area_its_Enter_key_breaks_the_line_and_Menu_closes_without_submitting()
    {
        var text = "";
        var submits = 0;
        var frames = new UiFrames(new DefaultUiState(), width: 1280f, height: 800f, body: ui =>
        {
            ui.TextEntry = _keyboard;
            using (ui.Column(new Box { Padding = new Spacing(20f) }))
            {
                if (ui.TextArea("area", ref text, width: 300f))
                    submits++;
            }
        });
        frames.Frame();
        frames.TapGamepad(GamepadButton.DpadDown).Frame(2);
        frames.TapGamepad(GamepadButton.A).Frame(2);
        frames.ClickOn(Selector.OfRole(SemanticRole.Button, "a")).Frame(2);
        frames.ClickOn(Selector.OfRole(SemanticRole.Button, "Enter")).Frame(2);
        frames.ClickOn(Selector.OfRole(SemanticRole.Button, "b")).Frame(2);
        frames.TapGamepad(GamepadButton.Menu).Frame(2);

        Assert.Equal("a\nb", text);
        Assert.Equal(0, submits);
        Assert.False(frames.Frame(ui => ui.IsEnteringText));
    }

    /// <summary>An entry that hands back the whole text, as Steam's gamepad text input does, ending as told.</summary>
    private sealed class Replacing : ITextEntry
    {
        public bool Available = true;
        public TextEntryStep Next = TextEntryStep.Waiting.Instance;

        public bool Begin(TextEntryRequest request)
        {
            Next = TextEntryStep.Waiting.Instance;
            return Available;
        }

        public TextEntryStep Step(Ui ui, TextEntryRequest request) => Next;

        public void End()
        {
        }
    }
}
