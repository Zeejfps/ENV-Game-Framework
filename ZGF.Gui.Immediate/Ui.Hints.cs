using ZGF.Desktop;

namespace ZGF.Gui.Immediate;

/// <summary>What gamepad <paramref name="Button"/> does now, in words for a footer of prompts: "Select", "Back".</summary>
public readonly record struct GamepadHint(GamepadButton Button, string Label);

/// <summary>The words for what the built-in widgets do with the buttons they take, in the app's language: activating
/// what has focus (A), backing out of what is on top (B), opening the focused item's menu (Menu) and beginning to type
/// into the focused text field through <see cref="Ui.TextEntry"/> (A).</summary>
public sealed record UsualHintLabels(string Activate, string Cancel, string ContextMenu, string EnterText);

/// <summary>What a built-in widget does with a button it takes, worded by <see cref="UsualHintLabels"/>.</summary>
public enum UsualHint
{
    /// <summary>A presses what has focus, as Enter and Space do.</summary>
    Activate,

    /// <summary>B backs out of what is on top, as Escape does.</summary>
    Cancel,

    /// <summary>Menu opens the focused item's menu.</summary>
    ContextMenu,

    /// <summary>A begins typing into the focused text field through <see cref="Ui.TextEntry"/>.</summary>
    EnterText,
}

public abstract partial class Ui
{
    /// <summary>How a hint recorded this frame speaks for its button.</summary>
    private enum HintKind : byte
    {
        /// <summary><see cref="Hint(GamepadButton, string)"/>: wins over usual ones, the last winning.</summary>
        Said,

        /// <summary><see cref="Hint(UsualHint)"/>: shown unless the button was said or taken back.</summary>
        Usual,

        /// <summary><see cref="NoHint"/>: takes the button's hint back, usual ones after it included.</summary>
        Nothing,
    }

    /// <summary>A hint as recorded, with the layer it was recorded in: only those of the frame's topmost layer count,
    /// which is known once the frame is recorded.</summary>
    private readonly record struct RecordedHint(GamepadButton Button, string Label, HintKind Kind, int Layer);

    private readonly List<RecordedHint> _hintsRecorded = new();
    private List<GamepadHint> _hintsResolved = new();
    private List<GamepadHint> _hintsShown = new();

    /// <summary>The words the built-in widgets' hints use; while null, they record none. Kept across frames: set it
    /// once, and again when the app's language changes.</summary>
    public UsualHintLabels? UsualHintLabels { get; set; }

    /// <summary>What the gamepad's buttons did as of the last frame recorded, for a footer of prompts: what that frame's
    /// topmost layer and what has focus there said with <see cref="Hint(GamepadButton, string)"/>, and the built-in
    /// widgets' usual hints, one per button, in the order of <see cref="GamepadButton"/>. A frame behind, as a footer is
    /// recorded before or beside what it hints at: a frame that records other hints than these asks for the next, which
    /// shows them. Nothing recorded under a dialog, a menu or anything else over it is here, from the frame it opens.</summary>
    public IReadOnlyList<GamepadHint> Hints => _hintsShown;

    /// <summary>Says, for this frame, that <paramref name="button"/> does what <paramref name="label"/> says: record it
    /// where the button is taken, by the layer that takes it (B going back a page) or by what has focus (A opening
    /// it), only while it does something. Counted only when recorded in the frame's topmost layer. The last hint for a
    /// button wins, and one recorded here always wins over a built-in widget's usual one.</summary>
    public void Hint(GamepadButton button, string label) =>
        _hintsRecorded.Add(new RecordedHint(button, label, HintKind.Said, RecordingLayer));

    /// <summary>Says, for this frame, that <paramref name="button"/> does nothing here, taking back any hint recorded for
    /// it so far in the same layer, a built-in widget's usual one included, which none later replaces: for an element
    /// that takes a button it does nothing with yet, such as a focused card that opens nothing. A later
    /// <see cref="Hint(GamepadButton, string)"/> for it still shows.</summary>
    public void NoHint(GamepadButton button) =>
        _hintsRecorded.Add(new RecordedHint(button, "", HintKind.Nothing, RecordingLayer));

    /// <summary>Says, for this frame, that the button of <paramref name="hint"/> does what it usually does, worded by
    /// <see cref="UsualHintLabels"/>: what a built-in widget records where it takes the button. Nothing while there
    /// are no labels, outside the topmost layer, or where <see cref="Hint(GamepadButton, string)"/> said otherwise.</summary>
    public void Hint(UsualHint hint)
    {
        var labels = UsualHintLabels;
        if (labels == null) return;
        var (button, label) = hint switch
        {
            UsualHint.Activate => (GamepadButton.A, labels.Activate),
            UsualHint.Cancel => (GamepadButton.B, labels.Cancel),
            UsualHint.ContextMenu => (GamepadButton.Menu, labels.ContextMenu),
            UsualHint.EnterText => (GamepadButton.A, labels.EnterText),
            _ => throw new ArgumentOutOfRangeException(nameof(hint), hint, "Not a usual hint."),
        };
        _hintsRecorded.Add(new RecordedHint(button, label, HintKind.Usual, RecordingLayer));
    }

    /// <summary>Resolves the hints of the frame's topmost layer, the only ones that count, in the order recorded, then
    /// in button order; asks for the next frame when they differ from those shown, so they never wait on something
    /// else to draw it. Run once every layer of the frame is recorded.</summary>
    private void EndHints()
    {
        var top = TopmostLayerRecorded;
        _hintsResolved.Clear();
        var said = GamepadButtons.None;
        foreach (var recorded in _hintsRecorded)
        {
            if (recorded.Layer != top) continue;
            var index = IndexOfHint(recorded.Button);
            switch (recorded.Kind)
            {
                case HintKind.Said:
                    Put(index, new GamepadHint(recorded.Button, recorded.Label));
                    said = said.With(recorded.Button);
                    break;
                case HintKind.Usual:
                    if (!said.Contains(recorded.Button))
                        Put(index, new GamepadHint(recorded.Button, recorded.Label));
                    break;
                case HintKind.Nothing:
                    if (index >= 0)
                        _hintsResolved.RemoveAt(index);
                    said = said.With(recorded.Button);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(recorded), recorded.Kind, "Not a kind of hint.");
            }
        }
        _hintsResolved.Sort(static (a, b) => a.Button.CompareTo(b.Button));
        if (!_hintsResolved.SequenceEqual(_hintsShown))
            RequestUpdate();
    }

    private int IndexOfHint(GamepadButton button)
    {
        for (var i = 0; i < _hintsResolved.Count; i++)
        {
            if (_hintsResolved[i].Button == button)
                return i;
        }
        return -1;
    }

    private void Put(int index, GamepadHint hint)
    {
        if (index < 0)
            _hintsResolved.Add(hint);
        else
            _hintsResolved[index] = hint;
    }

    /// <summary>The hints the frame just resolved become <see cref="Hints"/>, and a new frame records its own.</summary>
    private void BeginHints()
    {
        (_hintsShown, _hintsResolved) = (_hintsResolved, _hintsShown);
        _hintsRecorded.Clear();
    }
}
