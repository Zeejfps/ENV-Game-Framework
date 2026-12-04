using ZGF.Desktop;
using ZGF.Desktop.Input;
using ZGF.KeyboardModule;

namespace ZGF.Gui.Immediate.Widgets;

/// <summary>The words a <see cref="BuiltInKeyboard"/> shows, in the app's language: on its keys (<see cref="Space"/>,
/// <see cref="Shift"/>, <see cref="Backspace"/>, and the key ending a line as <see cref="Done"/>, <see cref="Search"/> or
/// <see cref="NewLine"/>) and in the hints of what the pad's buttons do (<see cref="Press"/>, <see cref="Close"/>,
/// <see cref="CaretBack"/>, <see cref="CaretForward"/>, and the layers' names).</summary>
public sealed record KeyboardWords(
    string Space,
    string Shift,
    string Backspace,
    string Done,
    string Search,
    string NewLine,
    string Press,
    string Close,
    string CaretBack,
    string CaretForward,
    string Letters,
    string Symbols,
    string Accents);

/// <summary>How large a <see cref="BuiltInKeyboard"/> is drawn, in points: each key <see cref="KeyHeight"/> tall with
/// its label at <see cref="FontSize"/>, <see cref="Gap"/> between keys, <see cref="Padding"/> round them, and at most
/// <see cref="MaxWidth"/> wide, centered along the window's bottom, <see cref="BottomInset"/> above it, leaving that room
/// in sight, as for a footer of the pad's prompts, and at least <see cref="SideInset"/> from either side, as inside a
/// TV's safe area.</summary>
public sealed record KeyboardLook(float KeyHeight, float FontSize, float Gap, float Padding, float MaxWidth, float BottomInset = 0f,
    float SideInset = 0f);

/// <summary>
/// An on-screen keyboard the app draws, for typing with a gamepad alone: an <see cref="ITextEntry"/> that edits in place,
/// sending what is typed into the field through the path a hardware keyboard's keys take (<see cref="TextEdit"/>). It
/// shows over everything, docked along the window's bottom, as a modal layer, so the pad, keys and pointer reach only it,
/// and focus moves among its keys by the d-pad, coming back to the field once it closes; when the field would be under
/// it, a line above it shows the field's text and caret. Its keys follow the language typed in
/// (<see cref="KeyboardLayout.For"/>): letters, numbers and symbols, and accents, each a layer.
/// The pad's buttons, each hinted (<see cref="Ui.Hint"/>):
/// A presses the focused key, B closes it (keeping what was typed), X deletes a character, Y types a space, LB and RB move
/// the caret, LT shifts (twice for capitals), RT shows the next layer, and Menu is Done: it submits a line, as Enter
/// does, and closes, or closes a field of several lines, whose own Enter key breaks the line. A pointer or a touch presses
/// its keys, and a press outside it closes it; a hardware keyboard still types into the field while it shows, Escape
/// closing it and Enter as Done. What is typed is never logged or kept: the keyboard holds no text of its own.
/// </summary>
public sealed class BuiltInKeyboard(KeyboardWords words, KeyboardLook look) : ITextEntry
{
    private const int KeyboardId = 0x6B657962;
    private const int FirstKeyRow = 1;

    private enum ShiftState
    {
        Off,
        Once,
        Locked,
    }

    private KeyboardLayer _layer;
    private ShiftState _shift;
    private bool _focusFirstKey;

    /// <summary>Whether a key had focus in the frame being recorded.</summary>
    private bool _keyFocused;

    /// <summary>The words the keyboard shows; set it again when the app's language changes.</summary>
    public KeyboardWords Words { get; set; } = words;

    /// <summary>How large it is drawn; set it again when the app's sizes change.</summary>
    public KeyboardLook Look { get; set; } = look;

    /// <summary>The id of the key at <paramref name="row"/> and <paramref name="column"/>, the same in every layer.</summary>
    public static int KeyId(Ui ui, int row, int column)
    {
        using (ui.UniqueId(KeyboardId))
            return ui.GetId(row * 64 + column);
    }

    public bool Begin(TextEntryRequest request)
    {
        _layer = KeyboardLayer.Letters;
        _shift = request.Kind == TextEntryKind.Name && request.Text.Length == 0 ? ShiftState.Once : ShiftState.Off;
        _focusFirstKey = true;
        return true;
    }

    public void End()
    {
        _layer = KeyboardLayer.Letters;
        _shift = ShiftState.Off;
        _focusFirstKey = false;
    }

    public TextEntryStep Step(Ui ui, TextEntryRequest request)
    {
        var edits = new List<TextEdit>();
        var close = false;
        var layout = KeyboardLayout.For(request.Language);
        var rows = layout.Rows(_layer);
        var theme = ui.Theme;
        var look = Look;
        var width = MathF.Max(0f, MathF.Min(ui.Width - look.SideInset * 2f, look.MaxWidth));
        var unit = (width - look.Padding * 2f - look.Gap * (KeyboardLayout.RowUnits - 1)) / KeyboardLayout.RowUnits;
        var panelHeight = rows.Count * look.KeyHeight + (rows.Count - 1) * look.Gap + look.Padding * 2f;
        var field = request.FieldRect;
        var covered = field.Height > 0f && field.Bottom > ui.Height - look.BottomInset - panelHeight;

        using (ui.UniqueId(KeyboardId))
        {
            using (ui.Modal(KeyboardId, new Box
            {
                AlignX = Align.Center,
                AlignY = Align.End,
                Padding = new Spacing(look.SideInset, 0f, look.SideInset, look.BottomInset),
            }))
            {
                // The modal's own element is what a press outside the keys lands on.
                if (ui.Interact(KeyboardId).Clicked)
                    close = true;
                close |= TakeHardware(ui, request, edits);
                close |= TakeButtons(ui, request, edits);
                Hints(ui, request);
                using (ui.Column(new Box
                {
                    Width = Sizing.Fixed(width),
                    Gap = look.Gap,
                    AlignX = Align.Center,
                }))
                {
                    if (covered)
                        Preview(ui, request, width);
                    using (ui.Column(ui.GetId("panel"), new Box
                    {
                        Width = Sizing.Fixed(width),
                        Padding = new Spacing(look.Padding),
                        Gap = look.Gap,
                        Background = theme.SurfaceRaised,
                        BorderColor = theme.Border,
                        BorderWidth = theme.BorderWidth,
                        Radius = theme.PopupRadius,
                    }))
                    {
                        _keyFocused = false;
                    for (var row = 0; row < rows.Count; row++)
                        {
                            using (ui.Row(new Box { Width = Sizing.Grow(), Height = Sizing.Fixed(look.KeyHeight), Gap = look.Gap }))
                            {
                                var keys = rows[row];
                                for (var column = 0; column < keys.Length; column++)
                                {
                                    var cap = keys[column];
                                    if (Key(ui, row, column, cap, unit, request))
                                        close |= Press(cap.Action, request, edits);
                                }
                            }
                        }
                    }
                }
            }
        }
        // Focus taken off the keys by what is under them, as a menu closing as the keyboard opens hands focus back to the
        // page it was over, comes back to the first key while the pad is in use, as nothing but a key can be pressed by it.
        if (!_focusFirstKey && !_keyFocused && !close && ui.Input.LastDevice == InputDevice.Gamepad)
            ui.Focus(KeyId(ui, FirstKeyRow, 0), takesText: false);
        _focusFirstKey = false;
        if (close)
            return new TextEntryStep.Dismissed(edits);
        return edits.Count == 0 ? new TextEntryStep.Typing(TextEntryStep.NoEdits) : new TextEntryStep.Typing(edits);
    }

    /// <summary>A hardware keyboard types into the field as it would without the keyboard showing: its keys and text go
    /// in as they are, Escape closes it and Enter is Done. Whether it closes.</summary>
    private static bool TakeHardware(Ui ui, TextEntryRequest request, List<TextEdit> edits)
    {
        var input = ui.Input;
        var close = false;
        var keys = input.Keys;
        for (var i = 0; i < keys.Count; i++)
        {
            var stroke = keys[i];
            switch (stroke.Key)
            {
                case KeyboardKey.Escape:
                    close = true;
                    break;
                case KeyboardKey.Enter when request.Kind != TextEntryKind.MultiLine:
                    edits.Add(new TextEdit.Press(stroke));
                    close = true;
                    break;
                default:
                    edits.Add(new TextEdit.Press(stroke));
                    break;
            }
        }
        while (input.Keys.Count > 0)
            input.TakeKeyAt(0);
        if (input.Text.Length > 0)
            edits.Add(new TextEdit.Type(input.Text));
        return close;
    }

    /// <summary>The pad's buttons other than A and the d-pad, which press and move among the keys. Whether one closes it.</summary>
    private bool TakeButtons(Ui ui, TextEntryRequest request, List<TextEdit> edits)
    {
        var input = ui.Input;
        var close = false;
        if (input.TakeGamepad(GamepadButton.B))
            close = true;
        if (input.TakeGamepad(GamepadButton.X))
            Press(KeyAction.Backspace.Key, request, edits);
        if (input.TakeGamepad(GamepadButton.Y))
            Press(KeyAction.Space.Key, request, edits);
        if (input.TakeGamepad(GamepadButton.LeftBumper))
            Press(new KeyAction.Caret(Forward: false), request, edits);
        if (input.TakeGamepad(GamepadButton.RightBumper))
            Press(new KeyAction.Caret(Forward: true), request, edits);
        if (input.TakeGamepad(GamepadButton.LeftTrigger) && _layer != KeyboardLayer.Symbols)
            Press(KeyAction.Shift.Key, request, edits);
        if (input.TakeGamepad(GamepadButton.RightTrigger))
            _layer = NextLayer(_layer);
        if (input.TakeGamepad(GamepadButton.Menu))
        {
            if (request.Kind != TextEntryKind.MultiLine)
                edits.Add(new TextEdit.Press(new KeyStroke(KeyboardKey.Enter, false, KeyModifiers.None)));
            close = true;
        }
        return close;
    }

    private static KeyboardLayer NextLayer(KeyboardLayer layer) => layer switch
    {
        KeyboardLayer.Letters => KeyboardLayer.Symbols,
        KeyboardLayer.Symbols => KeyboardLayer.Accents,
        KeyboardLayer.Accents => KeyboardLayer.Letters,
        _ => throw new ArgumentOutOfRangeException(nameof(layer), layer, "Not a keyboard layer."),
    };

    private string LayerName(KeyboardLayer layer) => layer switch
    {
        KeyboardLayer.Letters => Words.Letters,
        KeyboardLayer.Symbols => Words.Symbols,
        KeyboardLayer.Accents => Words.Accents,
        _ => throw new ArgumentOutOfRangeException(nameof(layer), layer, "Not a keyboard layer."),
    };

    private void Hints(Ui ui, TextEntryRequest request)
    {
        var words = Words;
        ui.Hint(GamepadButton.A, words.Press);
        ui.Hint(GamepadButton.B, words.Close);
        ui.Hint(GamepadButton.X, words.Backspace);
        ui.Hint(GamepadButton.Y, words.Space);
        ui.Hint(GamepadButton.LeftBumper, words.CaretBack);
        ui.Hint(GamepadButton.RightBumper, words.CaretForward);
        if (_layer != KeyboardLayer.Symbols)
            ui.Hint(GamepadButton.LeftTrigger, words.Shift);
        ui.Hint(GamepadButton.RightTrigger, LayerName(NextLayer(_layer)));
        ui.Hint(GamepadButton.Menu, request.Kind switch
        {
            TextEntryKind.Search => words.Search,
            _ => words.Done,
        });
    }

    /// <summary>Does what <paramref name="action"/> does, adding what it types to <paramref name="edits"/>. Whether it
    /// closes the keyboard.</summary>
    private bool Press(KeyAction action, TextEntryRequest request, List<TextEdit> edits)
    {
        switch (action)
        {
            case KeyAction.Character character:
                var text = Shifted(character.Text);
                if (Fits(request, edits, text))
                    edits.Add(new TextEdit.Type(text));
                if (_shift == ShiftState.Once)
                    _shift = ShiftState.Off;
                return false;
            case KeyAction.Backspace:
                edits.Add(new TextEdit.Press(new KeyStroke(KeyboardKey.Backspace, false, KeyModifiers.None)));
                return false;
            case KeyAction.Shift:
                _shift = _shift switch
                {
                    ShiftState.Off => ShiftState.Once,
                    ShiftState.Once => ShiftState.Locked,
                    ShiftState.Locked => ShiftState.Off,
                    _ => throw new InvalidOperationException("Unknown shift state."),
                };
                return false;
            case KeyAction.Space:
                if (Fits(request, edits, " "))
                    edits.Add(new TextEdit.Type(" "));
                return false;
            case KeyAction.Caret caret:
                var key = caret.Forward ? KeyboardKey.RightArrow : KeyboardKey.LeftArrow;
                edits.Add(new TextEdit.Press(new KeyStroke(key, false, KeyModifiers.None)));
                return false;
            case KeyAction.Done:
                if (request.Kind == TextEntryKind.MultiLine)
                {
                    // Shift+Enter breaks the line whether or not the field submits on Enter.
                    edits.Add(new TextEdit.Press(new KeyStroke(KeyboardKey.Enter, false, KeyModifiers.Shift)));
                    return false;
                }
                edits.Add(new TextEdit.Press(new KeyStroke(KeyboardKey.Enter, false, KeyModifiers.None)));
                return true;
            case KeyAction.ToLayer to:
                _layer = to.Layer;
                return false;
            default:
                throw new InvalidOperationException($"Unknown key action {action}.");
        }
    }

    /// <summary>Whether <paramref name="text"/> fits in the field, as it stands with <paramref name="edits"/> sent this
    /// frame, within its limit; a field with none takes anything.</summary>
    private static bool Fits(TextEntryRequest request, List<TextEdit> edits, string text)
    {
        if (request.MaxLength == null) return true;
        var length = request.Text.Length - request.Selection.Length;
        foreach (var edit in edits)
        {
            if (edit is TextEdit.Type typed)
                length += typed.Text.Length;
        }
        return length + text.Length <= request.MaxLength.Value;
    }

    private string Shifted(string text) => _shift == ShiftState.Off ? text : text.ToUpperInvariant();

    private string Label(KeyAction action, TextEntryRequest request) => action switch
    {
        KeyAction.Character character => _layer == KeyboardLayer.Symbols ? character.Text : Shifted(character.Text),
        KeyAction.Backspace => Words.Backspace,
        KeyAction.Shift => Words.Shift,
        KeyAction.Space => Words.Space,
        KeyAction.Caret caret => caret.Forward ? "→" : "←",
        KeyAction.Done => request.Kind switch
        {
            TextEntryKind.Search => Words.Search,
            TextEntryKind.MultiLine => Words.NewLine,
            _ => Words.Done,
        },
        KeyAction.ToLayer to => to.Layer switch
        {
            KeyboardLayer.Letters => "ABC",
            KeyboardLayer.Symbols => "?123",
            KeyboardLayer.Accents => "áé",
            _ => throw new ArgumentOutOfRangeException(nameof(action), to.Layer, "Not a keyboard layer."),
        },
        _ => throw new InvalidOperationException($"Unknown key action {action}."),
    };

    /// <summary>One key, <paramref name="unit"/> points a unit wide. Whether it was pressed, by the pad's A on it focused,
    /// a click or a touch.</summary>
    private bool Key(Ui ui, int row, int column, KeyCap cap, float unit, TextEntryRequest request)
    {
        var theme = ui.Theme;
        var look = Look;
        var id = ui.GetId(row * 64 + column);
        var label = Label(cap.Action, request);
        var press = ui.Pressable(id, enabled: true, out var activated, out var ring);
        if (_focusFirstKey && row == FirstKeyRow && column == 0)
            ui.Focus(id, takesText: false);
        _keyFocused |= ui.HasFocus(id);
        var lit = cap.Action switch
        {
            KeyAction.Shift => _shift != ShiftState.Off,
            KeyAction.Done => true,
            _ => false,
        };
        var fill = lit
            ? press.Held ? theme.AccentPressed : press.Hovered ? theme.AccentHovered : theme.Accent
            : theme.ControlFill(press.Held, press.Hovered, theme.Control);
        var radius = theme.CornerRadius;
        ui.Semantics(id, SemanticRole.Button, label);
        using (ui.Column(id, new Box
        {
            Width = Sizing.Fixed(cap.Width * unit + (cap.Width - 1) * look.Gap),
            Height = Sizing.Grow(),
            Gap = 0f,
            AlignX = Align.Center,
            AlignY = Align.Center,
            Background = fill,
            Radius = radius,
            BorderColor = _shift == ShiftState.Locked && cap.Action is KeyAction.Shift ? theme.OnAccent : null,
            BorderWidth = _shift == ShiftState.Locked && cap.Action is KeyAction.Shift ? theme.FocusRingWidth : null,
        }))
        {
            ui.Text(label, color: lit ? theme.OnAccent : theme.Text, size: look.FontSize);
            if (ring)
                ui.FocusRing(radius);
        }
        return press.Clicked || activated;
    }

    /// <summary>The field's text and caret, a line above the keys, for a field the keyboard would cover.</summary>
    private void Preview(Ui ui, TextEntryRequest request, float width)
    {
        var theme = ui.Theme;
        var look = Look;
        var text = request.Text;
        var caret = Math.Clamp(request.Selection.Caret, 0, text.Length);
        var inner = width - look.Padding * 2f;
        var caretX = ui.MeasureText(text, caret, look.FontSize);
        var shift = MathF.Max(0f, caretX - inner + theme.CaretWidth);
        using (ui.Row(ui.GetId("preview"), new Box
        {
            Width = Sizing.Fixed(width),
            Height = Sizing.Fixed(look.KeyHeight),
            Padding = new Spacing(look.Padding, 0f),
            AlignY = Align.Center,
            Background = theme.Field,
            BorderColor = theme.FocusRing,
            BorderWidth = theme.BorderWidth,
            Radius = theme.CornerRadius,
        }))
        using (ui.Row(new Box { Width = Sizing.Grow(), Height = Sizing.Grow(), Gap = 0f, Clip = true, ScrollX = shift, AlignY = Align.Center }))
        {
            if (text.Length > 0)
                ui.Text(text, size: look.FontSize);
            var lineHeight = ui.LineHeight(look.FontSize);
            using (ui.Float(0f, 0.5f, caretX - shift, -lineHeight / 2,
                new Box { Width = theme.CaretWidth, Height = lineHeight, Background = theme.Text }, z: 1)) { }
        }
    }
}
