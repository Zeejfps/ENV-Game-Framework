using ZGF.KeyboardModule;

namespace ZGF.Gui.Immediate;

public abstract partial class Ui
{
    /// <summary>The keys <see cref="KeyHeld"/> has been asked about, each timed on the frame's own input, before any layer
    /// hides keys from what is recorded under it.</summary>
    private readonly List<KeyHold> _keyHolds = new();

    private sealed class KeyHold(KeyboardKey key)
    {
        public readonly KeyboardKey Key = key;

        /// <summary>How long the key is to be held, as last asked.</summary>
        public double Seconds;

        /// <summary>The frame <see cref="KeyHeld"/> last asked in.</summary>
        public long AskedFrame = -1;

        /// <summary>When the key went down while asked about, by <see cref="RealTime"/>; NaN while it is up or not timed.</summary>
        public double DownSince = double.NaN;

        /// <summary>Whether the hold was reached as this frame began.</summary>
        public bool Reached;

        /// <summary>Whether the hold was reached and the key is still down: its strokes are kept from the input until it is let go of.</summary>
        public bool Taken;
    }

    /// <summary>
    /// Whether <paramref name="key"/>, held <paramref name="seconds"/>, was reached as this frame began: true for that one frame,
    /// as View held taking back a pad given away (<see cref="GamepadReclaimed"/>) is, for a key that does something held and
    /// something else tapped, as Escape held over a game that keeps its tap. Call it every frame the hold should count: the
    /// key is timed from a press on a frame after one that asked, and a frame that does not ask, the key let go of, or the
    /// window losing focus starts it again. A tap is never taken. Once reached, the key's presses and repeats are kept from
    /// <see cref="Input"/> until it is let go of, in every layer, so what the hold opens is not also closed by the key.
    /// It times the key whatever layer it is called in, as keys are timed before layers keep them from what is under them.
    /// </summary>
    public bool KeyHeld(KeyboardKey key, double seconds)
    {
        var hold = KeyHoldOf(key);
        hold.Seconds = seconds;
        hold.AskedFrame = _frame;
        return hold.Reached;
    }

    private KeyHold KeyHoldOf(KeyboardKey key)
    {
        foreach (var hold in _keyHolds)
        {
            if (hold.Key == key)
                return hold;
        }
        var added = new KeyHold(key);
        _keyHolds.Add(added);
        return added;
    }

    /// <summary>Before anything reads <paramref name="input"/>: times each key asked about last frame, and keeps a reached
    /// hold's key from the input until it is let go of.</summary>
    private void BeginKeyHolds(UiInput input)
    {
        foreach (var hold in _keyHolds)
        {
            hold.Reached = false;
            var released = WasReleased(input, hold.Key) || !input.IsForeground;
            if (hold.Taken)
            {
                input.TakeKey(hold.Key);
                if (released)
                    hold.Taken = false;
                continue;
            }
            if (hold.AskedFrame != _frame - 1 || released)
            {
                hold.DownSince = double.NaN;
                continue;
            }
            if (double.IsNaN(hold.DownSince) && WasFirstPressed(input, hold.Key))
                hold.DownSince = RealTime;
            if (double.IsNaN(hold.DownSince))
                continue;
            var held = RealTime - hold.DownSince;
            if (held < hold.Seconds)
            {
                // A key held still sends nothing until it repeats, so ask for the frame that reaches the hold.
                RequestUpdateIn(hold.Seconds - held);
                continue;
            }
            hold.DownSince = double.NaN;
            hold.Reached = true;
            hold.Taken = true;
            input.TakeKey(hold.Key);
        }
    }

    private static bool WasFirstPressed(UiInput input, KeyboardKey key)
    {
        foreach (var stroke in input.Keys)
        {
            if (stroke.Key == key && !stroke.IsRepeat)
                return true;
        }
        return false;
    }

    private static bool WasReleased(UiInput input, KeyboardKey key)
    {
        foreach (var stroke in input.ReleasedKeys)
        {
            if (stroke.Key == key)
                return true;
        }
        return false;
    }
}
