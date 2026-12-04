namespace ZGF.Gui.Immediate;

/// <summary>What a field asks to have typed into it, for an on-screen keyboard to suit itself to: a key that submits a
/// search, a capital to start a name, Enter that breaks the line.</summary>
public enum TextEntryKind
{
    /// <summary>One line of any text.</summary>
    SingleLine,

    /// <summary>One line searched for as it is typed, submitted by a Search key.</summary>
    Search,

    /// <summary>One line naming something, which starts with a capital.</summary>
    Name,

    /// <summary>Several lines: Enter breaks the line rather than submitting.</summary>
    MultiLine,
}

/// <summary>The selection in a field's text, as indices into it: <see cref="Anchor"/> where it began, <see cref="Caret"/>
/// where it ends and the caret is; the same for a caret with nothing selected.</summary>
public readonly record struct TextEntrySelection(int Anchor, int Caret)
{
    public int Start => Math.Min(Anchor, Caret);

    public int End => Math.Max(Anchor, Caret);

    public int Length => End - Start;
}

/// <summary>
/// A field asking for text without a keyboard, as one pressed with a gamepad's A: what an <see cref="ITextEntry"/> is
/// handed when entry begins, and again each frame while it goes on, as the field then stands.
/// </summary>
/// <param name="Field">The id of the field being typed into, which keeps it while focus moves across a keyboard.</param>
/// <param name="FieldRect">Where the field was laid out, in UI points from the window's top-left, so what shows the
/// keyboard can keep from covering it.</param>
/// <param name="Text">The field's text now.</param>
/// <param name="Selection">Its selection now, or its caret.</param>
/// <param name="MaxLength">The most characters the field takes; null for no limit.</param>
/// <param name="Language">The BCP 47 tag of the language typed in, as <see cref="Ui.TextLanguage"/> says, for a keyboard's
/// layout; null when the app said none.</param>
public sealed record TextEntryRequest(
    int Field,
    UiRect FieldRect,
    TextEntryKind Kind,
    string Text,
    TextEntrySelection Selection,
    int? MaxLength,
    string? Language);

/// <summary>One thing an <see cref="ITextEntry"/> that edits in place sends into the field, which edits as it does for a
/// hardware keyboard's.</summary>
public abstract record TextEdit
{
    private TextEdit()
    {
    }

    /// <summary>A key pressed, as the keyboard's: a Backspace, an arrow moving the caret, Enter submitting.</summary>
    public sealed record Press(KeyStroke Stroke) : TextEdit;

    /// <summary>Text typed, in place of the selection.</summary>
    public sealed record Type(string Text) : TextEdit;
}

/// <summary>Where an entry stands after a frame of its <see cref="ITextEntry"/>: going on, or ended one of the ways the
/// two kinds of implementation end. An implementation that edits in place only ever goes on with
/// <see cref="Typing"/> and ends with <see cref="Dismissed"/>; one that replaces the text only goes on with
/// <see cref="Waiting"/> and ends with <see cref="Submitted"/> or <see cref="Cancelled"/>.</summary>
public abstract record TextEntryStep
{
    private TextEntryStep()
    {
    }

    /// <summary>Editing in place goes on: <see cref="Edits"/>, in order, go into the field, none for none.</summary>
    public sealed record Typing(IReadOnlyList<TextEdit> Edits) : TextEntryStep;

    /// <summary>Editing in place ended, once <see cref="Edits"/> went into the field: what was typed stays, as
    /// dismissing says neither submit nor cancel, so the field is never rolled back. A submit is an Enter among the
    /// edits.</summary>
    public sealed record Dismissed(IReadOnlyList<TextEdit> Edits) : TextEntryStep;

    /// <summary>Replacing on submit goes on: nothing reaches the field until it ends.</summary>
    public sealed record Waiting : TextEntryStep
    {
        public static Waiting Instance { get; } = new();

        private Waiting()
        {
        }
    }

    /// <summary>Replacing on submit ended with <see cref="Text"/>, the field's whole text now, which it submits.</summary>
    public sealed record Submitted(string Text) : TextEntryStep;

    /// <summary>Replacing on submit ended with nothing: the field stays as it was.</summary>
    public sealed record Cancelled : TextEntryStep
    {
        public static Cancelled Instance { get; } = new();

        private Cancelled()
        {
        }
    }

    /// <summary>No edits, as an entry going on with nothing typed this frame sends.</summary>
    public static IReadOnlyList<TextEdit> NoEdits { get; } = Array.Empty<TextEdit>();
}

/// <summary>
/// The way text is typed without a keyboard, as with a gamepad: an on-screen keyboard the app draws
/// (<c>BuiltInKeyboard</c>), or Steam's. The app gives one to <see cref="Ui.TextEntry"/> where the pad is how the app is
/// used; the framework's text fields then begin entry when activated with the pad's A, pressed with the pointer (as a
/// touch arrives), or when the app asks (<see cref="Ui.AskTextEntry"/>), rather than taking focus for a hardware keyboard,
/// which still types into the field through the entry; with none nothing changes.
/// An implementation works one of two ways, as each of Steam's keyboards does: it edits in place, sending keys and text
/// into the field as a hardware keyboard would (<see cref="TextEntryStep.Typing"/>, ending
/// <see cref="TextEntryStep.Dismissed"/>), or it hands back the whole text once submitted, or cancelled
/// (<see cref="TextEntryStep.Waiting"/>, ending <see cref="TextEntryStep.Submitted"/> or
/// <see cref="TextEntryStep.Cancelled"/>). The field being typed into is kept apart from where focus is, so moving
/// focus across a keyboard never moves it, and focus goes back to it once entry ends.
/// </summary>
public interface ITextEntry
{
    /// <summary>Entry begins for <paramref name="request"/>, the frame a field asks; false when this implementation cannot
    /// take it now, as when Steam says its keyboard is not there, and the field then takes focus as it would for a hardware
    /// keyboard.</summary>
    bool Begin(TextEntryRequest request);

    /// <summary>Each frame entry goes on, the one it begins included, once the app's frame is recorded, so what it records
    /// is over everything: shows whatever it shows and says where entry stands. <paramref name="request"/> is the field as
    /// it stands this frame. Once it says entry ended it is not stepped again.</summary>
    TextEntryStep Step(Ui ui, TextEntryRequest request);

    /// <summary>Entry ends without this implementation ending it, as when the field is no longer drawn or the app ends
    /// it: let go of whatever shows, keeping nothing of the text.</summary>
    void End();
}
