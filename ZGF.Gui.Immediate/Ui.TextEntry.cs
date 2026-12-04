namespace ZGF.Gui.Immediate;

public abstract partial class Ui
{
    /// <summary>An entry under way: the field typed into, as it last stood, and what its <see cref="ITextEntry"/> said that
    /// the field has yet to take.</summary>
    private sealed class EntrySession(ITextEntry provider, TextEntryRequest request, long frame)
    {
        public readonly ITextEntry Provider = provider;
        public TextEntryRequest Request = request;

        /// <summary>The edits sent since the field last took them, in order.</summary>
        public readonly List<TextEdit> Pending = new();

        /// <summary>How the entry goes on while nothing is pending: <see cref="TextEntryStep.Typing"/> with no edits, or
        /// <see cref="TextEntryStep.Waiting"/> once the implementation said it replaces the text.</summary>
        public TextEntryStep Going = new TextEntryStep.Typing(TextEntryStep.NoEdits);

        /// <summary>How the entry ended, once its implementation said so, for the field to take; null while it goes on.</summary>
        public TextEntryStep? Ended;

        /// <summary>The frame the field last asked after it, so an entry whose field is no longer drawn ends.</summary>
        public long SeenFrame = frame;
    }

    private ITextEntry? _textEntry;
    private EntrySession? _entry;
    private int _entryAskedField;
    private long _entryAskedFrame;

    /// <summary>
    /// How text is typed without a keyboard, as with a gamepad, or null for a hardware keyboard alone, the default. Kept
    /// across frames: set it where the pad is how the app is used, as a layout made for one. While set, the framework's
    /// text fields begin entry through it when activated with the pad's A, pressed with the pointer, as a touch on a
    /// handheld's screen arrives, or asked by <see cref="AskTextEntry"/>; while the pad is not in use a focused field takes
    /// a hardware keyboard's keys as it does without one. Setting another ends an entry under way.
    /// </summary>
    public ITextEntry? TextEntry
    {
        get => _textEntry;
        set
        {
            if (ReferenceEquals(value, _textEntry)) return;
            _textEntry = value;
            if (_entry != null && !ReferenceEquals(_entry.Provider, value))
                EndTextEntry();
        }
    }

    /// <summary>The BCP 47 tag of the language text is typed in, such as <c>es</c>, which every
    /// <see cref="TextEntryRequest"/> carries for a keyboard's layout; null for none said. Kept across frames.</summary>
    public string? TextLanguage { get; set; }

    /// <summary>Whether a text field activated now begins entry through <see cref="TextEntry"/>: there is one, and the
    /// gamepad was used last, so the field acts as a button that opens it rather than taking keys.</summary>
    public bool PadEntersText => _textEntry != null && _input.LastDevice == InputDevice.Gamepad;

    /// <summary>Whether text is being entered through <see cref="TextEntry"/> now, into any field.</summary>
    public bool IsEnteringText => _entry != null && _entry.Ended == null;

    /// <summary>The right stick, as <see cref="UiInput.GamepadScroll"/> reads it, while text is being entered, read in whichever
    /// layer is recorded: a keyboard over the field leaves the stick to it, so what is typed into (a page) can scroll, as to
    /// bring the field above the keyboard; zero while no text is entered.</summary>
    public ZGF.Geometry.PointF TextEntryScroll => IsEnteringText ? _input.GamepadScroll : default;

    /// <summary>Whether the field with <paramref name="fieldId"/> is being typed into through <see cref="TextEntry"/>, or its
    /// entry ended with something it has yet to take, so it is still being edited, though focus is elsewhere.</summary>
    public bool HoldsTextEntry(int fieldId) => _entry != null && _entry.Request.Field == fieldId;

    /// <summary>Asks the field with <paramref name="fieldId"/> to begin entry when it is next drawn, this frame or the next,
    /// as a flow that needs text does (a button opening a search, say): through <see cref="TextEntry"/> when there is
    /// one, else by taking focus for the keyboard.</summary>
    public void AskTextEntry(int fieldId)
    {
        _entryAskedField = fieldId;
        _entryAskedFrame = _frame;
        RequestUpdate();
    }

    /// <summary>Whether <see cref="AskTextEntry"/> asked for the field with <paramref name="fieldId"/>, this frame or the
    /// last; takes the ask. For a text field, as it is drawn.</summary>
    public bool TakeTextEntryAsked(int fieldId)
    {
        if (_entryAskedField != fieldId || _frame - _entryAskedFrame > 1) return false;
        _entryAskedField = 0;
        return true;
    }

    /// <summary>Begins entry into the field <paramref name="request"/> names, through <see cref="TextEntry"/>, ending one
    /// into another field. Whether it began; false with no <see cref="TextEntry"/> or one that cannot take it now, when the
    /// field takes focus for the keyboard instead. For a text field, as it is drawn.</summary>
    public bool BeginTextEntry(TextEntryRequest request)
    {
        if (_textEntry == null) return false;
        if (_entry != null)
        {
            if (_entry.Request.Field == request.Field && _entry.Ended == null) return true;
            EndTextEntry();
        }
        if (!_textEntry.Begin(request)) return false;
        _entry = new EntrySession(_textEntry, request, _frame);
        RequestUpdate();
        return true;
    }

    /// <summary>
    /// For the field with <paramref name="fieldId"/>, as it is drawn each frame: null while it is not being typed into.
    /// Otherwise how its entry stands, which the field acts on: <see cref="TextEntryStep.Typing"/> with the edits sent
    /// since it last asked, in order, applied as a hardware keyboard's keys and text would be;
    /// <see cref="TextEntryStep.Waiting"/>; or, once, how it ended, <see cref="TextEntryStep.Dismissed"/> with the last
    /// edits, <see cref="TextEntryStep.Submitted"/> with the text to put in place of its own, or
    /// <see cref="TextEntryStep.Cancelled"/>. Entry into a field that stops asking ends.
    /// </summary>
    public TextEntryStep? TakeTextEntry(int fieldId)
    {
        var entry = _entry;
        if (entry == null || entry.Request.Field != fieldId) return null;
        entry.SeenFrame = _frame;
        if (entry.Ended != null)
        {
            _entry = null;
            return entry.Ended;
        }
        if (entry.Pending.Count == 0)
            return entry.Going;
        var edits = entry.Pending.ToArray();
        entry.Pending.Clear();
        return new TextEntryStep.Typing(edits);
    }

    /// <summary>Tells the entry into <paramref name="request"/>'s field how the field stands now, once it applied what it
    /// took, so what shows the entry shows it as it is. For a text field, each frame it is typed into.</summary>
    public void UpdateTextEntry(TextEntryRequest request)
    {
        var entry = _entry;
        if (entry == null || entry.Request.Field != request.Field || entry.Ended != null) return;
        entry.Request = request;
    }

    /// <summary>Ends the entry under way, if any, keeping whatever was typed into the field: for the app, as when what
    /// the field is on goes away.</summary>
    public void EndTextEntry()
    {
        var entry = _entry;
        if (entry == null) return;
        _entry = null;
        if (entry.Ended == null)
            entry.Provider.End();
        RequestUpdate();
    }

    /// <summary>Once the app's frame is recorded and before the hints are: steps the entry under way, which records over
    /// everything, keeping what it says for its field to take; an entry whose field was not drawn this frame ends.</summary>
    private void StepTextEntry()
    {
        var entry = _entry;
        if (entry == null) return;
        if (entry.SeenFrame != _frame)
        {
            _entry = null;
            if (entry.Ended == null)
                entry.Provider.End();
            return;
        }
        if (entry.Ended != null) return;
        var step = entry.Provider.Step(this, entry.Request);
        switch (step)
        {
            case TextEntryStep.Typing typing:
                if (typing.Edits.Count == 0) break;
                entry.Pending.AddRange(typing.Edits);
                RequestUpdate();
                break;
            case TextEntryStep.Waiting:
                entry.Going = step;
                break;
            case TextEntryStep.Dismissed dismissed:
                entry.Pending.AddRange(dismissed.Edits);
                entry.Ended = new TextEntryStep.Dismissed(entry.Pending.ToArray());
                entry.Pending.Clear();
                RequestUpdate();
                break;
            case TextEntryStep.Submitted:
            case TextEntryStep.Cancelled:
                entry.Pending.Clear();
                entry.Ended = step;
                RequestUpdate();
                break;
            default:
                throw new InvalidOperationException($"Unknown text entry step {step}.");
        }
    }
}
