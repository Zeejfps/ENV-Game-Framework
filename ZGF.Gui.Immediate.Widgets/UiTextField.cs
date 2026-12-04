using ZGF.Desktop;
using ZGF.Desktop.Input;
using ZGF.Geometry;
using ZGF.KeyboardModule;

namespace ZGF.Gui.Immediate.Widgets;

/// <summary>Where an <see cref="UiWidgets.InlineEdit"/> stands after this frame.</summary>
public enum InlineEditResult
{
    Editing,

    /// <summary>Enter was pressed, or focus moved elsewhere: keep the text.</summary>
    Committed,

    /// <summary>Escape was pressed: drop the text.</summary>
    Cancelled,
}

/// <summary>How a <see cref="UiWidgets.TextField"/> looks while it is not being edited.</summary>
public enum FieldLook
{
    /// <summary>A box on the field color, always.</summary>
    Boxed,

    /// <summary>Plain text, as a value in a table's cell: the outline shows while the pointer is over
    /// it, and the box while it has focus.</summary>
    Cell,
}

public static partial class UiWidgets
{
    /// <summary>The id of the cross that empties the clearable field <paramref name="fieldId"/>.</summary>
    internal static int ClearButtonId(int fieldId) => HashCode.Combine(fieldId, "clear");

    /// <summary>The id of the menu the field <paramref name="fieldId"/> opens right-clicked.</summary>
    internal static int TextMenuId(int fieldId) => HashCode.Combine(fieldId, "text-menu");

    private const double CaretBlinkSeconds = 0.53;
    private const int MaxUndo = 100;

    private enum EditKind
    {
        None,
        Typing,
        Deleting,
    }

    private readonly record struct TextSnapshot(string Text, int Caret, int Anchor);

    private sealed class TextFieldState
    {
        public readonly TextSelection Selection = new();
        public float Shift;
        public string Known = "";
        public EditKind LastEdit;
        public readonly List<TextSnapshot> Undo = new();
        public readonly List<TextSnapshot> Redo = new();
        public double BlinkFrom;

        /// <summary>Whether the field had the focus when last drawn, so one that selects all on focus knows
        /// the frame it gets it.</summary>
        public bool HadFocus;

        /// <summary>While the press that focused a select-all-on-focus field is held: the pointer leaves the
        /// whole text selected rather than placing the caret.</summary>
        public bool SelectingAll;

        /// <summary>Whether the clipboard held text when the field's menu opened, so Paste is offered
        /// without reading the clipboard every frame the menu shows.</summary>
        public bool CanPaste;

        /// <summary>In a text area, the x Up and Down keep the caret at as they pass shorter lines;
        /// negative until the first of them.</summary>
        public float GoalX = -1f;

        /// <summary>The text with the composition in it at the caret, as <see cref="GetShownText"/>
        /// last made it, and what it was made from.</summary>
        public string Shown = "";
        public string ShownFrom = "";
        public PreeditText ShownPreedit = PreeditText.Empty;
        public int ShownCaret;

        public int Caret => Selection.Caret;
        public int Anchor => Selection.Anchor;
        public bool HasSelection => Selection.HasSelection;
        public int SelectionStart => Selection.Start;
        public int SelectionEnd => Selection.End;

        public void Select(int anchor, int caret)
        {
            Selection.Select(anchor, caret);
            LastEdit = EditKind.None;
            GoalX = -1f;
        }
    }

    private static uint FieldBackground(UiTheme theme, FieldLook look, bool focused)
    {
        if (look == FieldLook.Cell && !focused)
            return 0u;
        return theme.Field;
    }

    /// <summary>The field's outline: the focus color while focused, unless the theme rings focus outside the
    /// field (<see cref="UiTheme.FocusRingGap"/>, drawn by <see cref="FocusRing"/>), stronger while hovered, and for a
    /// cell none otherwise. The width stays, so the text does not move.</summary>
    private static uint FieldBorder(UiTheme theme, FieldLook look, bool focused, bool hovered)
    {
        if (focused && theme.FocusRingGap <= 0f)
            return theme.FocusRing;
        if (hovered)
            return theme.BorderStrong;
        if (look == FieldLook.Cell)
            return 0u;
        return theme.Border;
    }

    /// <summary>Edits <paramref name="text"/> in place. Returns true when Enter is pressed while
    /// the field has focus. Supports mouse selection (drag, shift-click, double-click for a word,
    /// triple-click for everything), word-wise movement and deletion, the clipboard, and undo. The
    /// field is a Tab stop. <paramref name="leadingIcon"/> is a glyph drawn before the text;
    /// <paramref name="hint"/> is muted text at the end — a shortcut —
    /// left out while the field is too narrow to keep room for typing. <paramref name="look"/> says
    /// how it looks while not being edited. When not <paramref name="enabled"/> it shows
    /// <paramref name="text"/> greyed out and ignores input. A <paramref name="clearable"/> field shows a
    /// cross at its end while it holds text, which empties it and leaves the field focused. A field that
    /// <paramref name="selectAllOnFocus"/> selects its whole text when it gets the focus, by a click or Tab, so
    /// typing replaces it, as a number field does; a click once it has the focus places the caret as usual.
    /// <paramref name="align"/> places text narrower than the field: at its end, say, for a number; text
    /// wider than the field starts at its start and scrolls with the caret, whatever the alignment.
    /// While <see cref="Ui.TextEntry"/> is set and the pad is in use (<see cref="Ui.PadEntersText"/>), the field is a stop
    /// that takes no keys, and A on it, a press of the pointer on it while it is set (a touch arrives as one), or
    /// <see cref="Ui.AskTextEntry"/>, begins entry through it as
    /// <paramref name="entryKind"/>, the field drawn as focused and edited by what the entry sends, while focus is on
    /// whatever the entry shows; it comes back to the field once entry ends. <paramref name="maxLength"/>, when given,
    /// is the most characters typing, pasting or an entry may leave in it.</summary>
    public static bool TextField(this Ui ui, string id, ref string text, string? placeholder = null, Sizing? width = null, IconGlyph? leadingIcon = null,
        string? hint = null, FieldLook look = FieldLook.Boxed, bool enabled = true, bool clearable = false, bool selectAllOnFocus = false,
        Align align = Align.Start, TextEntryKind entryKind = TextEntryKind.SingleLine, int? maxLength = null)
    {
        if (!enabled)
        {
            DisabledField(ui, id, text, placeholder, width, leadingIcon);
            return false;
        }
        return Field(ui, id, ref text, placeholder, width, leadingIcon, hint, inline: false, look, clearable, selectAllOnFocus, align,
            entryKind: entryKind, maxLength: maxLength);
    }

    /// <summary>A boxed field's look, its text in <see cref="UiTheme.TextDisabled"/>, taking no input.</summary>
    private static void DisabledField(Ui ui, string id, string text, string? placeholder, Sizing? width, IconGlyph? leadingIcon)
    {
        var theme = ui.Theme;
        using (ui.Row(new Box
        {
            Width = width ?? Sizing.Grow(MinFieldWidth),
            Height = theme.ControlHeight,
            Padding = new Spacing(theme.FieldPaddingX, 0f),
            Gap = theme.GapTight,
            Background = theme.Control,
            BorderColor = theme.Border,
            BorderWidth = theme.BorderWidth,
            Radius = theme.CornerRadius,
        }))
        {
            ui.Semantics(SemanticRole.TextField, placeholder, SemanticStates.Disabled, text, name: id);
            if (leadingIcon != null)
                ui.Glyph(leadingIcon.Value, theme.TextDisabled, theme.IconSize, new Box { Width = theme.IconSize });
            using (ui.Row(new Box { Width = Sizing.Grow(), Height = Sizing.Grow(), Gap = 0f, Clip = true }))
                ui.Text(text.Length > 0 ? text : placeholder ?? "", color: theme.TextDisabled);
        }
    }

    /// <summary>Edits <paramref name="text"/> in place of the label it replaces, as in a rename: a
    /// field one line tall, its text where the label's was, outlined in the focus color. On the frame
    /// <paramref name="begin"/> is true it takes focus with the whole text selected. Enter, or focus
    /// moving elsewhere, commits; Escape cancels. Editing works as in <see cref="TextField"/>.</summary>
    public static InlineEditResult InlineEdit(this Ui ui, string id, ref string text, bool begin = false, Sizing? width = null)
    {
        var fieldId = ui.GetId(id);
        if (begin)
        {
            var state = ui.GetState<TextFieldState>(fieldId);
            state.Known = text;
            state.Undo.Clear();
            state.Redo.Clear();
            state.Shift = 0f;
            state.Select(0, text.Length);
            ui.Focus(fieldId, padEnters: true);
        }
        // While an entry types into it, focus is on what the entry shows; the field takes what it sent once it ends.
        else if (!ui.HasFocus(fieldId) && !ui.HoldsTextEntry(fieldId))
        {
            return InlineEditResult.Committed;
        }
        if (ui.Input.TakeKey(KeyboardKey.Escape))
            return InlineEditResult.Cancelled;
        return Field(ui, id, ref text, null, width, null, null, inline: true, FieldLook.Boxed) ? InlineEditResult.Committed : InlineEditResult.Editing;
    }

    private static bool Field(Ui ui, string id, ref string text, string? placeholder, Sizing? width, IconGlyph? leadingIcon, string? hint,
        bool inline, FieldLook look, bool clearable = false, bool selectAllOnFocus = false, Align align = Align.Start, float? paddingEnd = null,
        TextEntryKind entryKind = TextEntryKind.SingleLine, int? maxLength = null)
    {
        var theme = ui.Theme;
        var padding = inline ? theme.InlineEditPaddingX : theme.FieldPaddingX;
        var endPadding = paddingEnd ?? padding;
        var i = ui.Interact(id);
        if (i.Hovered || i.Held) ui.SetCursor(MouseCursor.Text);

        var state = ui.GetState<TextFieldState>(i.Id);
        Adopt(state, text);

        var focused = ui.TabStop(i.Id, takesText: true, padEnters: true);
        var (caretBefore, anchorBefore, textBefore) = (state.Caret, state.Anchor, text);
        var hasRect = ui.TryGetRect(i.Id, out var rect);
        var entry = FollowEntry(ui, i.Id, state, ref text, ref focused, i.Pressed, rect, entryKind, maxLength, area: null);
        var lead = leadingIcon != null ? theme.IconSize + theme.GapTight : 0f;
        var hintWidth = hint != null ? ui.MeasureText(hint, theme.FontSizeSmall) + theme.GapTight : 0f;
        var showHint = hint != null && (!hasRect || rect.Width - padding - endPadding - lead - hintWidth >= MinFieldWidth);
        var clear = clearable && text.Length > 0;
        var clearWidth = clear ? theme.TabCloseSize + theme.GapTight : 0f;
        var trail = (showHint ? hintWidth : 0f) + clearWidth;
        var textLeft = rect.X + padding + lead;
        // A field laid out for the first time has no rect yet; one of a fixed width knows its width anyway, so its
        // text is aligned from the first frame it shows.
        var fieldWidth = hasRect ? rect.Width : width != null && width.Value.Kind == SizingKind.Fixed ? width.Value.Value : float.NaN;
        var innerWidth = float.IsNaN(fieldWidth) ? float.PositiveInfinity : fieldWidth - padding - endPadding - lead - trail;
        // How far in from the start text narrower than the field sits; it scrolls as a negative shift.
        var indent = Indent(align, innerWidth, text.Length > 0 ? ui.MeasureText(text) : 0f);
        var preedit = focused ? ui.Input.Composition : PreeditText.Empty;

        if (i.Pressed)
        {
            if (!preedit.IsEmpty)
            {
                ui.ResetComposition();
                preedit = PreeditText.Empty;
            }
            if (!focused) state.Shift = 0f;
        }
        var gainsFocus = selectAllOnFocus && !state.HadFocus;
        if (i.Pressed && gainsFocus)
            state.SelectingAll = true;
        if (!i.Held)
            state.SelectingAll = false;
        var pointing = !state.SelectingAll && (i.Pressed || (i.Held && focused && hasRect));
        if (pointing)
        {
            var at = ui.CaretAt(text, ui.Input.Pointer.X - textLeft + state.Shift - indent);
            SelectWithPointer(ui, i, state.Selection, text, at, focused && IsShiftHeld(ui), textLeft, textLeft + innerWidth);
            state.LastEdit = EditKind.None;
        }
        if (i.Pressed && !entry.Entering)
        {
            ui.Focus(i.Id, padEnters: true);
            focused = true;
        }
        if (gainsFocus && focused)
            state.Select(0, text.Length);
        if (i.ClickedWith(PointerButton.Right))
        {
            if (!preedit.IsEmpty)
            {
                ui.ResetComposition();
                preedit = PreeditText.Empty;
            }
            if (!focused) state.Shift = 0f;
            OpenTextMenu(ui, i.Id, state, ui.CaretAt(text, ui.Input.Pointer.X - textLeft + state.Shift - indent));
        }
        // While the menu shows it takes the keys, so the field edits nothing.
        var menuShown = TextMenu(ui, i.Id, state, ref text, area: null, maxLength);
        if (menuShown)
            focused = true;

        var submitted = entry.Submitted;
        if (focused && !menuShown)
        {
            if (!preedit.IsEmpty && state.HasSelection)
                Replace(state, ref text, state.SelectionStart, state.SelectionEnd, "", EditKind.None);
            submitted |= Edit(ui, state, ref text, area: null, maxLength);
            focused = ui.HasFocus(i.Id);
        }
        if (!focused)
            preedit = PreeditText.Empty;
        state.HadFocus = focused;
        if (entry.Entering)
            ui.UpdateTextEntry(EntryRequest(ui, i.Id, rect, entryKind, text, state, maxLength));
        // A field being typed into through an entry is drawn as focused, though focus is on what the entry shows.
        var editing = focused || entry.Entering;
        // Typed into through an entry, as a built-in keyboard, whose focused key holds the focus ring: the field shows it is the
        // one being edited by its border in the accent, at the ring's width, and its caret, never a second ring.
        var typedThrough = entry.Entering && !focused;

        var shown = GetShownText(state, text, preedit);
        var caretX = 0f;
        var anchorX = 0f;
        var lineHeight = ui.LineHeight();
        if (editing)
        {
            caretX = ui.MeasureText(shown, state.Caret + preedit.Caret);
            anchorX = state.HasSelection ? ui.MeasureText(text, state.Anchor) : caretX;
            state.Shift = FollowCaret(state.Shift, caretX, innerWidth, ui.MeasureText(shown));

            if (state.Caret != caretBefore || state.Anchor != anchorBefore || !ReferenceEquals(text, textBefore) || i.Pressed)
                state.BlinkFrom = ui.RealTime;
            if (hasRect && focused)
                ui.SetImeCaret(new UiRect(textLeft + indent + caretX - state.Shift, rect.Y + (rect.Height - lineHeight) / 2, theme.CaretWidth, lineHeight));
        }
        var shift = (editing ? state.Shift : 0f) - indent;
        ui.Semantics(i.Id, SemanticRole.TextField, placeholder, value: text);

        using (ui.Row(i.Id, new Box
        {
            Width = width ?? Sizing.Grow(MinFieldWidth),
            Height = inline ? lineHeight + theme.InlineEditPaddingY * 2 : theme.ControlHeight,
            Padding = new Spacing(padding, 0f, endPadding, 0f),
            Gap = theme.GapTight,
            Background = FieldBackground(theme, look, editing),
            BorderColor = typedThrough ? theme.Accent : FieldBorder(theme, look, editing, i.Hovered),
            BorderWidth = typedThrough ? MathF.Max(theme.BorderWidth, theme.FocusRingWidth) : theme.BorderWidth,
            Radius = inline ? theme.RadiusSmall : theme.CornerRadius,
        }))
        {
            if (editing && !typedThrough && theme.FocusRingGap > 0f)
                FocusRing(ui, inline ? theme.RadiusSmall : theme.CornerRadius);
            if (leadingIcon != null)
                ui.Glyph(leadingIcon.Value, theme.TextMuted, theme.IconSize, new Box { Width = theme.IconSize });

            using (ui.Row(new Box { Width = Sizing.Grow(), Height = Sizing.Grow(), Gap = 0f, Clip = true, ScrollX = shift }))
            {
                if (editing && state.HasSelection)
                {
                    var from = MathF.Min(caretX, anchorX) - shift;
                    var to = MathF.Max(caretX, anchorX) - shift;
                    PaintSpan(ui, from, to, theme.TextSelection, lineHeight);
                }

                if (!preedit.IsEmpty)
                    UnderlineComposition(ui, shown, state.Caret, preedit, shift, lineHeight);

                if (shown.Length > 0)
                    ui.Text(shown);
                else if (placeholder != null)
                    ui.Text(placeholder, color: theme.TextMuted);

                if (editing && !state.HasSelection && CaretVisible(ui, state))
                {
                    using (ui.Float(0f, 0.5f, caretX - shift, -lineHeight / 2,
                        new Box { Width = theme.CaretWidth, Height = lineHeight, Background = theme.Text }, z: 1)) { }
                }
            }

            if (showHint)
                ui.Text(hint!, color: theme.TextMuted, size: theme.FontSizeSmall);
            // Drawn after the field's own row takes the pointer, so a click on it is the cross's alone.
            if (clear && ui.CloseButton(ClearButtonId(i.Id), tabStop: false))
            {
                text = "";
                ui.Focus(i.Id, padEnters: true);
            }
        }
        return submitted;
    }

    private static float Indent(Align align, float innerWidth, float textWidth)
    {
        if (float.IsInfinity(innerWidth) || textWidth >= innerWidth)
            return 0f;
        return align switch
        {
            Align.End => innerWidth - textWidth,
            Align.Center => (innerWidth - textWidth) / 2f,
            _ => 0f,
        };
    }

    /// <summary>What the field shows: <paramref name="text"/> with <paramref name="preedit"/> in it at
    /// the caret, made again only when one of them or the caret changed, so a composition held still
    /// allocates nothing.</summary>
    private static string GetShownText(TextFieldState state, string text, PreeditText preedit)
    {
        if (preedit.IsEmpty)
            return text;
        if (ReferenceEquals(preedit, state.ShownPreedit) && state.Caret == state.ShownCaret && text == state.ShownFrom)
            return state.Shown;
        state.Shown = text.Insert(state.Caret, preedit.Text);
        state.ShownFrom = text;
        state.ShownPreedit = preedit;
        state.ShownCaret = state.Caret;
        return state.Shown;
    }

    /// <summary>Takes up <paramref name="text"/> when the caller changed it since the field last
    /// edited it: the undo history goes, and the selection stays inside it.</summary>
    private static void Adopt(TextFieldState state, string text)
    {
        if (ReferenceEquals(text, state.Known) || text == state.Known)
            return;
        state.Known = text;
        state.Undo.Clear();
        state.Redo.Clear();
        state.Select(Math.Min(state.Anchor, text.Length), Math.Min(state.Caret, text.Length));
    }

    private static void UnderlineComposition(Ui ui, string shown, int start, PreeditText preedit, float shift, float lineHeight)
    {
        var theme = ui.Theme;
        var blocks = preedit.Blocks;
        if (blocks.Count == 0)
        {
            Underline(ui, shown, start, start + preedit.Text.Length, shift, lineHeight, theme.BorderWidth);
            return;
        }
        for (var b = 0; b < blocks.Count; b++)
        {
            var from = start + blocks[b].Start;
            Underline(ui, shown, from, from + blocks[b].Length, shift, lineHeight,
                b == preedit.FocusedBlock ? theme.FocusRingWidth : theme.BorderWidth);
        }
    }

    private static void Underline(Ui ui, string shown, int from, int to, float shift, float lineHeight, float thickness)
    {
        var left = ui.MeasureText(shown, from) - shift;
        var right = ui.MeasureText(shown, to) - shift;
        PaintSpan(ui, left, right, ui.Theme.Text, thickness, (lineHeight - thickness) / 2);
    }

    private static bool CaretVisible(Ui ui, TextFieldState state)
    {
        var phase = (ui.RealTime - state.BlinkFrom) % (CaretBlinkSeconds * 2);
        ui.RequestAmbientUpdateIn(CaretBlinkSeconds - phase % CaretBlinkSeconds);
        return phase < CaretBlinkSeconds;
    }

    /// <summary>What a key did to a field.</summary>
    private enum StrokeEdit
    {
        /// <summary>It edited the text or moved the caret, or did nothing.</summary>
        Edited,

        /// <summary>It submits the text, as Enter does.</summary>
        Submit,

        /// <summary>It leaves the field, as Escape does.</summary>
        Leave,
    }

    /// <summary>Applies this frame's keys and typing to <paramref name="text"/>. Returns true when they
    /// submit it. A null <paramref name="area"/> edits one line; otherwise the lines of a text area.</summary>
    private static bool Edit(Ui ui, TextFieldState state, ref string text, AreaEditing? area, int? maxLength)
    {
        foreach (var stroke in ui.Input.Keys)
        {
            switch (EditStroke(ui, state, ref text, stroke, area, maxLength))
            {
                case StrokeEdit.Edited:
                    break;
                case StrokeEdit.Submit:
                    return true;
                case StrokeEdit.Leave:
                    ui.ClearFocus();
                    return false;
                default:
                    throw new InvalidOperationException("Unknown stroke edit.");
            }
        }

        if (ui.Input.Text.Length > 0)
            Insert(state, ref text, ui.Input.Text, EditKind.Typing, maxLength);
        return false;
    }

    /// <summary>Applies the key <paramref name="stroke"/> to <paramref name="text"/>, as <see cref="Edit"/> does each.</summary>
    private static StrokeEdit EditStroke(Ui ui, TextFieldState state, ref string text, KeyStroke stroke, AreaEditing? area, int? maxLength)
    {
        var shortcut = (stroke.Modifiers & (KeyModifiers.Control | KeyModifiers.Super)) != 0;
        var byWord = (stroke.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) != 0;
        var extend = (stroke.Modifiers & KeyModifiers.Shift) != 0;
        var caret = state.Caret;
        var collapses = !extend && !byWord && state.HasSelection;
        switch (stroke.Key)
        {
            case KeyboardKey.UpArrow when area != null:
                MoveLine(ui, state, text, area.Value, -1, extend);
                break;
            case KeyboardKey.DownArrow when area != null:
                MoveLine(ui, state, text, area.Value, 1, extend);
                break;
            case KeyboardKey.Home when area != null && !shortcut:
                Move(state, LineStart(ui, text, area.Value, caret), extend);
                break;
            case KeyboardKey.End when area != null && !shortcut:
                Move(state, LineEnd(ui, text, area.Value, caret), extend);
                break;
            case KeyboardKey.Enter when area != null && !shortcut && (extend || !area.Value.SubmitOnEnter):
                Insert(state, ref text, "\n", EditKind.None, maxLength);
                break;
            case KeyboardKey.LeftArrow when collapses:
                Move(state, state.SelectionStart, extend);
                break;
            case KeyboardKey.LeftArrow:
                Move(state, StepLeft(text, caret, byWord), extend);
                break;
            case KeyboardKey.RightArrow when collapses:
                Move(state, state.SelectionEnd, extend);
                break;
            case KeyboardKey.RightArrow:
                Move(state, StepRight(text, caret, byWord), extend);
                break;
            case KeyboardKey.Home:
                Move(state, 0, extend);
                break;
            case KeyboardKey.End:
                Move(state, text.Length, extend);
                break;
            case KeyboardKey.Backspace when state.HasSelection:
            case KeyboardKey.Delete when state.HasSelection:
                Replace(state, ref text, state.SelectionStart, state.SelectionEnd, "", EditKind.None);
                break;
            case KeyboardKey.Backspace when caret > 0:
                Replace(state, ref text, StepLeft(text, caret, byWord), caret, "", EditKind.Deleting);
                break;
            case KeyboardKey.Delete when caret < text.Length:
                Replace(state, ref text, caret, StepRight(text, caret, byWord), "", EditKind.Deleting);
                break;
            case KeyboardKey.A when shortcut:
                state.Select(0, text.Length);
                break;
            case KeyboardKey.C when shortcut && state.HasSelection:
                Copy(ui, state, text);
                break;
            case KeyboardKey.X when shortcut && state.HasSelection:
                Cut(ui, state, ref text);
                break;
            case KeyboardKey.V when shortcut:
                Paste(ui, state, ref text, area, maxLength);
                break;
            case KeyboardKey.Z when shortcut && extend:
            case KeyboardKey.Y when shortcut:
                Restore(state, ref text, state.Redo, state.Undo);
                break;
            case KeyboardKey.Z when shortcut:
                Restore(state, ref text, state.Undo, state.Redo);
                break;
            case KeyboardKey.Enter:
                return StrokeEdit.Submit;
            case KeyboardKey.Escape:
                return StrokeEdit.Leave;
        }
        return StrokeEdit.Edited;
    }

    /// <summary>Puts <paramref name="insert"/> in place of the selection, as much of it as <paramref name="maxLength"/>
    /// leaves room for.</summary>
    private static void Insert(TextFieldState state, ref string text, string insert, EditKind kind, int? maxLength)
    {
        var fitted = Fit(insert, text, state.SelectionStart, state.SelectionEnd, maxLength);
        if (fitted.Length == 0 && !state.HasSelection) return;
        Replace(state, ref text, state.SelectionStart, state.SelectionEnd, fitted, kind);
    }

    /// <summary>As much of <paramref name="insert"/> as fits in <paramref name="text"/> in place of its characters from
    /// <paramref name="start"/> to <paramref name="end"/>, within <paramref name="maxLength"/>, never splitting a
    /// surrogate pair.</summary>
    private static string Fit(string insert, string text, int start, int end, int? maxLength)
    {
        if (maxLength == null) return insert;
        var room = maxLength.Value - (text.Length - (end - start));
        if (room <= 0) return "";
        if (insert.Length <= room) return insert;
        if (char.IsHighSurrogate(insert[room - 1]))
            room--;
        return insert[..room];
    }

    private static void Copy(Ui ui, TextFieldState state, string text) => ui.ClipboardText = state.Selection.Of(text);

    private static void Cut(Ui ui, TextFieldState state, ref string text)
    {
        Copy(ui, state, text);
        Replace(state, ref text, state.SelectionStart, state.SelectionEnd, "", EditKind.None);
    }

    /// <summary>Puts the clipboard's text in place of the selection, its line breaks made spaces in a
    /// field of one line.</summary>
    private static void Paste(Ui ui, TextFieldState state, ref string text, AreaEditing? area, int? maxLength)
    {
        var pasted = ui.ClipboardText.ReplaceLineEndings(area != null ? "\n" : " ");
        if (pasted.Length > 0)
            Insert(state, ref text, pasted, EditKind.None, maxLength);
    }

    /// <summary>Opens the menu of the field <paramref name="fieldId"/>, right-clicked at the text index
    /// <paramref name="at"/>: the field takes focus, its caret moving there unless that is inside the
    /// selection, which the menu then acts on.</summary>
    private static void OpenTextMenu(Ui ui, int fieldId, TextFieldState state, int at)
    {
        if (!state.HasSelection || at < state.SelectionStart || at > state.SelectionEnd)
            state.Select(at, at);
        state.LastEdit = EditKind.None;
        state.GoalX = -1f;
        state.CanPaste = ui.ClipboardText.Length > 0;
        ui.Focus(fieldId);
        ui.OpenContextMenu(TextMenuId(fieldId));
    }

    /// <summary>Records the field's menu: Cut, Copy, Paste and Select All in the app's words, each doing
    /// what its keys do. Returns true while it shows, the frame an item is picked included, and keeps the
    /// field focused meanwhile, as a press on the menu would otherwise take focus away.</summary>
    private static bool TextMenu(Ui ui, int fieldId, TextFieldState state, ref string text, AreaEditing? area, int? maxLength)
    {
        using var menu = ui.ContextMenu(TextMenuId(fieldId));
        if (!menu.IsOpen)
            return false;
        var words = ui.Words;
        if (ui.MenuItem(words.Cut, Shortcut.Command(KeyboardKey.X), enabled: state.HasSelection, id: "cut"))
            Cut(ui, state, ref text);
        if (ui.MenuItem(words.Copy, Shortcut.Command(KeyboardKey.C), enabled: state.HasSelection, id: "copy"))
            Copy(ui, state, text);
        if (ui.MenuItem(words.Paste, Shortcut.Command(KeyboardKey.V), enabled: state.CanPaste, id: "paste"))
            Paste(ui, state, ref text, area, maxLength);
        ui.MenuSeparator();
        var partly = state.SelectionStart > 0 || state.SelectionEnd < text.Length;
        if (ui.MenuItem(words.SelectAll, Shortcut.Command(KeyboardKey.A), enabled: partly, id: "select-all"))
            state.Select(0, text.Length);
        ui.Focus(fieldId);
        return true;
    }

    private static void Move(TextFieldState state, int caret, bool extend) =>
        state.Select(extend ? state.Anchor : caret, caret);

    // Runs of typing, or of deleting, merge into one undo step until the caret moves or the kind
    // of edit changes.
    private static void Replace(TextFieldState state, ref string text, int start, int end, string insert, EditKind kind)
    {
        if (kind == EditKind.None || kind != state.LastEdit)
        {
            if (state.Undo.Count == MaxUndo) state.Undo.RemoveAt(0);
            state.Undo.Add(new TextSnapshot(text, state.Caret, state.Anchor));
        }
        state.Redo.Clear();

        text = string.Concat(text.AsSpan(0, start), insert, text.AsSpan(end));
        state.Known = text;
        state.Selection.Select(start + insert.Length, start + insert.Length);
        state.LastEdit = kind;
        state.GoalX = -1f;
    }

    private static void Restore(TextFieldState state, ref string text, List<TextSnapshot> from, List<TextSnapshot> to)
    {
        if (from.Count == 0) return;
        to.Add(new TextSnapshot(text, state.Caret, state.Anchor));
        var snapshot = from[^1];
        from.RemoveAt(from.Count - 1);
        text = snapshot.Text;
        state.Known = text;
        state.Select(snapshot.Anchor, snapshot.Caret);
    }

    private static int StepLeft(string text, int caret, bool byWord) =>
        byWord ? TextBoundaries.PrevWord(text, caret, splitPunctuation: true) : TextBoundaries.Prev(text, caret);

    private static int StepRight(string text, int caret, bool byWord) =>
        byWord ? TextBoundaries.NextWord(text, caret, splitPunctuation: true) : TextBoundaries.Next(text, caret);
}
