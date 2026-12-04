using ZGF.Desktop;

namespace ZGF.Gui.Immediate.Widgets;

public static partial class UiWidgets
{
    /// <summary>How a field took part in text entry this frame: whether it is being typed into through
    /// <see cref="Ui.TextEntry"/> still, and whether what the entry sent submits it.</summary>
    private readonly record struct FieldEntry(bool Entering, bool Submitted);

    /// <summary>
    /// The text field <paramref name="fieldId"/>'s part in entry through <see cref="Ui.TextEntry"/>, before it takes keys
    /// of its own: applies what the entry under way into it sent, as a hardware keyboard's keys and text would be, or how
    /// it ended; and begins entry when the app asked (<see cref="Ui.AskTextEntry"/>) or the pad's A pressed it focused,
    /// focusing it first, so focus comes back to it once entry ends. A press of the pointer on it, <paramref name="pressed"/>,
    /// begins entry too while there is a <see cref="Ui.TextEntry"/>, as a touch on a handheld's screen arrives as one and
    /// it may have no keyboard; a hardware keyboard still types into the field meanwhile, through the entry. Asked with no
    /// entry to begin, it takes focus for the keyboard instead. A focused field the pad's A would open says so
    /// (<see cref="UsualHint.EnterText"/>).
    /// </summary>
    private static FieldEntry FollowEntry(Ui ui, int fieldId, TextFieldState state, ref string text, ref bool focused, bool pressed, UiRect rect,
        TextEntryKind kind, int? maxLength, AreaEditing? area)
    {
        var submitted = false;
        var entering = false;
        var step = ui.TakeTextEntry(fieldId);
        switch (step)
        {
            case null:
                break;
            case TextEntryStep.Typing typing:
                submitted = ApplyEdits(ui, state, ref text, typing.Edits, area, maxLength);
                entering = true;
                break;
            case TextEntryStep.Waiting:
                entering = true;
                break;
            case TextEntryStep.Dismissed dismissed:
                submitted = ApplyEdits(ui, state, ref text, dismissed.Edits, area, maxLength);
                break;
            case TextEntryStep.Submitted replaced:
                Replace(state, ref text, 0, text.Length, Fit(replaced.Text, text, 0, text.Length, maxLength), EditKind.None);
                submitted = true;
                break;
            case TextEntryStep.Cancelled:
                break;
            default:
                throw new InvalidOperationException($"Unknown text entry step {step}.");
        }

        var asked = ui.TakeTextEntryAsked(fieldId);
        var padOpens = !entering && focused && ui.PadEntersText;
        if (padOpens)
            ui.Hint(UsualHint.EnterText);
        if (!entering && (asked || (padOpens && ui.Input.TakeGamepad(GamepadButton.A)) || (pressed && ui.TextEntry != null)))
        {
            var begins = ui.BeginTextEntry(EntryRequest(ui, fieldId, rect, kind, text, state, maxLength));
            // Entry it could not begin leaves the field taking keys, as with none.
            ui.Focus(fieldId, padEnters: begins);
            focused = !begins;
            entering = begins;
        }
        return new FieldEntry(entering, submitted);
    }

    /// <summary>The field as an entry is asked for, as it stands.</summary>
    private static TextEntryRequest EntryRequest(Ui ui, int fieldId, UiRect rect, TextEntryKind kind, string text, TextFieldState state,
        int? maxLength) =>
        new(fieldId, rect, kind, text, new TextEntrySelection(state.Anchor, state.Caret), maxLength, ui.TextLanguage);

    /// <summary>Applies <paramref name="edits"/>, in order, as a hardware keyboard's keys and text are applied; a key that
    /// would leave the field does nothing, as the entry decides when it ends. Whether one submits the text.</summary>
    private static bool ApplyEdits(Ui ui, TextFieldState state, ref string text, IReadOnlyList<TextEdit> edits, AreaEditing? area,
        int? maxLength)
    {
        var submitted = false;
        foreach (var edit in edits)
        {
            switch (edit)
            {
                case TextEdit.Press press:
                    if (EditStroke(ui, state, ref text, press.Stroke, area, maxLength) == StrokeEdit.Submit)
                        submitted = true;
                    break;
                case TextEdit.Type typed:
                    Insert(state, ref text, area != null ? typed.Text : typed.Text.ReplaceLineEndings(" "), EditKind.Typing, maxLength);
                    break;
                default:
                    throw new InvalidOperationException($"Unknown text edit {edit}.");
            }
        }
        return submitted;
    }
}
