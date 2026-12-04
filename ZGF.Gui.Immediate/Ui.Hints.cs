using ZGF.Desktop;

namespace ZGF.Gui.Immediate;

/// <summary>What gamepad <paramref name="Button"/> does now, in words for a footer of prompts: "Select", "Back".</summary>
public readonly record struct GamepadHint(GamepadButton Button, string Label);

/// <summary>The words for what the built-in widgets do with the buttons they take, in the app's language: activating
/// what has focus (A), backing out of what is on top (B) and opening the focused item's menu (Menu).</summary>
public sealed record UsualHintLabels(string Activate, string Cancel, string ContextMenu);

/// <summary>What a built-in widget does with a button it takes, worded by <see cref="UsualHintLabels"/>.</summary>
public enum UsualHint
{
    /// <summary>A presses what has focus, as Enter and Space do.</summary>
    Activate,

    /// <summary>B backs out of what is on top, as Escape does.</summary>
    Cancel,

    /// <summary>Menu opens the focused item's menu.</summary>
    ContextMenu,
}

public abstract partial class Ui
{
    private List<GamepadHint> _hintsRecorded = new();
    private List<GamepadHint> _hintsShown = new();

    /// <summary>Whether the hint recorded for each button came from <see cref="Hint(GamepadButton, string)"/>, which a
    /// widget's usual hint does not replace.</summary>
    private GamepadButtons _hintsExplicit;

    /// <summary>The words the built-in widgets' hints use; while null, they record none. Kept across frames: set it
    /// once, and again when the app's language changes.</summary>
    public UsualHintLabels? UsualHintLabels { get; set; }

    /// <summary>What the gamepad's buttons did as of the last frame recorded, for a footer of prompts: what the topmost
    /// layer and what has focus there said with <see cref="Hint(GamepadButton, string)"/>, and the built-in widgets'
    /// usual hints, one per button, in the order of <see cref="GamepadButton"/>. A frame behind, as a footer is
    /// recorded before or beside what it hints at: a frame that records other hints than these asks for the next, which
    /// shows them. Nothing recorded under a dialog, a menu or anything
    /// else over it is here.</summary>
    public IReadOnlyList<GamepadHint> Hints => _hintsShown;

    /// <summary>Says, for this frame, that <paramref name="button"/> does what <paramref name="label"/> says: record it
    /// where the button is taken, by the layer that takes it (B going back a page) or by what has focus (A opening
    /// it), only while it does something. Dropped outside the topmost layer. The last hint for a button wins, and
    /// one recorded here always wins over a built-in widget's usual one.</summary>
    public void Hint(GamepadButton button, string label)
    {
        if (_block != InputBlock.None) return;
        Record(new GamepadHint(button, label), explicitly: true);
    }

    /// <summary>Says, for this frame, that <paramref name="button"/> does nothing here, taking back any hint recorded for
    /// it so far, a built-in widget's usual one included, which none later replaces: for an element that takes a button
    /// it does nothing with yet, such as a focused card that opens nothing. A later
    /// <see cref="Hint(GamepadButton, string)"/> for it still shows. Dropped outside the topmost layer.</summary>
    public void NoHint(GamepadButton button)
    {
        if (_block != InputBlock.None) return;
        for (var i = _hintsRecorded.Count - 1; i >= 0; i--)
        {
            if (_hintsRecorded[i].Button == button)
                _hintsRecorded.RemoveAt(i);
        }
        _hintsExplicit = _hintsExplicit.With(button);
    }

    /// <summary>Says, for this frame, that the button of <paramref name="hint"/> does what it usually does, worded by
    /// <see cref="UsualHintLabels"/>: what a built-in widget records where it takes the button. Nothing while there
    /// are no labels, outside the topmost layer, or where <see cref="Hint(GamepadButton, string)"/> said otherwise.</summary>
    public void Hint(UsualHint hint)
    {
        var labels = UsualHintLabels;
        if (labels == null || _block != InputBlock.None) return;
        var (button, label) = hint switch
        {
            UsualHint.Activate => (GamepadButton.A, labels.Activate),
            UsualHint.Cancel => (GamepadButton.B, labels.Cancel),
            UsualHint.ContextMenu => (GamepadButton.Menu, labels.ContextMenu),
            _ => throw new ArgumentOutOfRangeException(nameof(hint), hint, "Not a usual hint."),
        };
        Record(new GamepadHint(button, label), explicitly: false);
    }

    private void Record(GamepadHint hint, bool explicitly)
    {
        var index = -1;
        for (var i = 0; i < _hintsRecorded.Count; i++)
        {
            if (_hintsRecorded[i].Button != hint.Button) continue;
            index = i;
            break;
        }
        if (index < 0)
        {
            if (!explicitly && _hintsExplicit.Contains(hint.Button)) return;
            _hintsRecorded.Add(hint);
        }
        else
        {
            if (!explicitly && _hintsExplicit.Contains(hint.Button)) return;
            _hintsRecorded[index] = hint;
        }
        if (explicitly)
            _hintsExplicit = _hintsExplicit.With(hint.Button);
    }

    /// <summary>Asks for the next frame when this one recorded other hints than it shows, so they never wait on
    /// something else to draw it.</summary>
    private void EndHints()
    {
        _hintsRecorded.Sort(static (a, b) => a.Button.CompareTo(b.Button));
        if (!_hintsRecorded.SequenceEqual(_hintsShown))
            RequestUpdate();
    }

    /// <summary>The hints the frame just recorded become <see cref="Hints"/>, in button order (<see cref="EndHints"/> sorted them), and a new frame records
    /// its own.</summary>
    private void BeginHints()
    {
        (_hintsShown, _hintsRecorded) = (_hintsRecorded, _hintsShown);
        _hintsRecorded.Clear();
        _hintsExplicit = GamepadButtons.None;
    }
}
