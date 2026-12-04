using ZGF.Desktop;
using ZGF.Geometry;

namespace ZGF.Gui.Immediate;

/// <summary>Turns the gamepad's state, read again and again, into strokes in a <see cref="UiInput"/>, as keys come:
/// a press, repeats while held, a release. The left stick is the d-pad too, the triggers are buttons, and the right
/// stick is <see cref="UiInput.GamepadScroll"/>. Time is passed in, in seconds on any clock that only moves forward,
/// so the host's wall clock and a test's virtual one drive it alike.</summary>
internal sealed class GamepadPoller
{
    /// <summary>How far from rest a stick must lean before it counts, of its full travel; what is left is spread over
    /// 0 to 1 again.</summary>
    internal const float DeadZone = 0.2f;

    /// <summary>How far the left stick, past its dead zone, must lean in a direction to press that d-pad direction.</summary>
    internal const float StickPress = 0.5f;

    /// <summary>How far the left stick must come back for that direction to be let go of; below
    /// <see cref="StickPress"/>, so a stick held near the line does not chatter.</summary>
    internal const float StickRelease = 0.35f;

    /// <summary>How far a trigger must be pulled to press it, and how far back to let it go.</summary>
    internal const float TriggerPress = 0.5f;
    internal const float TriggerRelease = 0.35f;

    /// <summary>The seconds a repeating button is held before its first repeat, and between repeats after.</summary>
    internal const double RepeatDelay = 0.4;
    internal const double RepeatInterval = 0.08;

    private const int ButtonCount = (int)GamepadButton.RightTrigger + 1;

    private static readonly GamepadButtons Repeating = GamepadButtons.Of(
        GamepadButton.DpadUp, GamepadButton.DpadRight, GamepadButton.DpadDown, GamepadButton.DpadLeft,
        GamepadButton.LeftBumper, GamepadButton.RightBumper, GamepadButton.LeftTrigger, GamepadButton.RightTrigger);

    private readonly double[] _nextRepeat = new double[ButtonCount];

    /// <summary>What the strokes said is held.</summary>
    private GamepadButtons _held;

    /// <summary>Buttons held when <see cref="ReleaseAll"/> let go of them, which do not press again until let go.</summary>
    private GamepadButtons _ignored;

    /// <summary>The d-pad directions the left stick holds, and the triggers pulled, kept between reads for their
    /// hysteresis.</summary>
    private GamepadButtons _fromAxes;

    /// <summary>The pads connected, by slot, and what each last engaged: what it held, the triggers pulled and the
    /// sticks out of their dead zones, so a pad that starts engaging something new becomes the active one.</summary>
    private readonly Dictionary<int, Engagement> _engaged = new();

    private readonly List<ConnectedGamepad> _counted = new();
    private readonly HashSet<int> _seen = new();
    private ConnectedGamepad? _active;

    /// <summary>Reads <paramref name="pads"/>, every pad connected, at <paramref name="now"/>: those that count
    /// (<see cref="GamepadReadings.Counts"/>) merged into one, as <see cref="Read(GamepadState, double, UiInput)"/>
    /// reads it, and which of them is active, the last to press a button, pull a trigger or lean a stick past its dead
    /// zone, written into <paramref name="input"/> with the pads that count. When the active pad goes, the first left
    /// that counts is; with none used yet, the first connected. True also when the active pad changed.</summary>
    public bool Read(IReadOnlyList<GamepadReading> pads, double now, UiInput input)
    {
        _counted.Clear();
        _seen.Clear();
        var merged = GamepadState.Disconnected;
        ConnectedGamepad? engaged = null;
        foreach (var reading in pads)
        {
            if (!GamepadReadings.Counts(reading.Pad, pads)) continue;
            _counted.Add(reading.Pad);
            merged = merged.MergedWith(reading.State);
            var slot = reading.Pad.Slot;
            _seen.Add(slot);
            var engagement = EngagementOf(reading.State);
            var before = _engaged.TryGetValue(slot, out var was) ? was : default;
            if (engaged == null && engagement.Adds(before))
                engaged = reading.Pad;
            _engaged[slot] = engagement;
        }
        if (_engaged.Count != _seen.Count)
        {
            foreach (var slot in _engaged.Keys.ToArray())
            {
                if (!_seen.Contains(slot))
                    _engaged.Remove(slot);
            }
        }
        var previous = _active;
        if (engaged != null)
            _active = engaged;
        else if (_active == null || !_counted.Contains(_active.Value))
            _active = _counted.Count > 0 ? _counted[0] : null;
        input.ReadGamepads(_counted, _active);
        var stroked = Read(merged, now, input);
        return stroked || previous != _active;
    }

    /// <summary>What a pad engages: the buttons held, the triggers pulled past where they press, and each stick out of
    /// its dead zone.</summary>
    private readonly record struct Engagement(GamepadButtons Held, bool LeftStick, bool RightStick)
    {
        /// <summary>Whether this engages anything <paramref name="before"/> did not.</summary>
        public bool Adds(Engagement before) => !Held.Except(before.Held).IsEmpty || (LeftStick && !before.LeftStick) ||
            (RightStick && !before.RightStick);
    }

    private static Engagement EngagementOf(GamepadState state)
    {
        var held = state.Held;
        if (state.LeftTrigger > TriggerPress) held = held.With(GamepadButton.LeftTrigger);
        if (state.RightTrigger > TriggerPress) held = held.With(GamepadButton.RightTrigger);
        return new Engagement(held, Outside(state.LeftX, state.LeftY) != default, Outside(state.RightX, state.RightY) != default);
    }

    /// <summary>Reads <paramref name="state"/> at <paramref name="now"/>, writing what changed since the last read into
    /// <paramref name="input"/>: presses, releases, the repeats now due (at most one each per read), and where the right
    /// stick points. True when the next frame has something of the pad's to act on: a stroke, or the right stick
    /// leaning, which scrolls every frame it does. Pads read this way, already merged, have no identity: the active pad
    /// is untouched.</summary>
    public bool Read(GamepadState state, double now, UiInput input)
    {
        var stroked = false;
        input.ReadGamepad(state);
        var held = HeldOf(state);
        _ignored = _ignored.Intersect(held);
        held = held.Except(_ignored);
        for (var button = GamepadButton.A; button <= GamepadButton.RightTrigger; button++)
        {
            var was = _held.Contains(button);
            var down = held.Contains(button);
            if (down && !was)
            {
                input.GamepadAction(button, InputAction.Press);
                _nextRepeat[(int)button] = now + RepeatDelay;
                stroked = true;
            }
            else if (!down && was)
            {
                input.GamepadAction(button, InputAction.Release);
                stroked = true;
            }
            else if (down && Repeating.Contains(button) && now >= _nextRepeat[(int)button])
            {
                input.GamepadAction(button, InputAction.Repeat);
                var next = _nextRepeat[(int)button] + RepeatInterval;
                _nextRepeat[(int)button] = next > now ? next : now + RepeatInterval;
                stroked = true;
            }
        }
        _held = held;

        var left = Outside(state.LeftX, state.LeftY);
        if (left != default)
            input.UseGamepad();
        var scroll = Outside(state.RightX, state.RightY);
        input.ScrollGamepad(scroll);
        return stroked || scroll != default;
    }

    /// <summary>Lets go of everything held, as when the app goes behind another: a release for each, and none of them
    /// presses again until it is let go of and pressed anew. The right stick stops scrolling, and the pad reads as at rest.</summary>
    public void ReleaseAll(UiInput input)
    {
        for (var button = GamepadButton.A; button <= GamepadButton.RightTrigger; button++)
        {
            if (_held.Contains(button))
                input.GamepadAction(button, InputAction.Release);
        }
        _ignored = _ignored.Union(_held);
        _held = GamepadButtons.None;
        input.ScrollGamepad(default);
        // Still connected, but at rest: what is held is let go of, as nothing reads it until the app is in front again.
        input.ReadGamepad(input.GamepadConnected ? GamepadState.Connected() : GamepadState.Disconnected);
    }

    /// <summary>The buttons <paramref name="state"/> holds, with the d-pad directions its left stick leans in and the
    /// triggers pulled.</summary>
    private GamepadButtons HeldOf(GamepadState state)
    {
        if (!state.IsConnected)
        {
            _fromAxes = GamepadButtons.None;
            return GamepadButtons.None;
        }
        var stick = Outside(state.LeftX, state.LeftY);
        var axes = GamepadButtons.None;
        axes = Lean(axes, GamepadButton.DpadRight, stick.X, stick.Y);
        axes = Lean(axes, GamepadButton.DpadLeft, -stick.X, stick.Y);
        axes = Lean(axes, GamepadButton.DpadDown, stick.Y, stick.X);
        axes = Lean(axes, GamepadButton.DpadUp, -stick.Y, stick.X);
        axes = Pull(axes, GamepadButton.LeftTrigger, state.LeftTrigger);
        axes = Pull(axes, GamepadButton.RightTrigger, state.RightTrigger);
        _fromAxes = axes;
        return state.Held.Union(axes);
    }

    /// <summary>Holds <paramref name="direction"/> while the stick leans <paramref name="along"/> it: pressed past
    /// <see cref="StickPress"/> when it leans more that way than <paramref name="across"/> it, so a stick pushed
    /// straight presses one direction, and let go below <see cref="StickRelease"/>.</summary>
    private GamepadButtons Lean(GamepadButtons axes, GamepadButton direction, float along, float across)
    {
        var holds = _fromAxes.Contains(direction)
            ? along > StickRelease
            : along > StickPress && along > MathF.Abs(across);
        return holds ? axes.With(direction) : axes;
    }

    private GamepadButtons Pull(GamepadButtons axes, GamepadButton trigger, float pulled)
    {
        var holds = _fromAxes.Contains(trigger) ? pulled > TriggerRelease : pulled > TriggerPress;
        return holds ? axes.With(trigger) : axes;
    }

    /// <summary>Where a stick at <paramref name="x"/>, <paramref name="y"/> points with its dead zone taken out: zero
    /// within <see cref="DeadZone"/> of rest, and from there to full travel spread over 0 to 1, keeping its direction.</summary>
    internal static PointF Outside(float x, float y)
    {
        var length = MathF.Sqrt(x * x + y * y);
        if (length <= DeadZone)
            return default;
        var scale = MathF.Min(1f, (length - DeadZone) / (1f - DeadZone)) / length;
        return new PointF(x * scale, y * scale);
    }
}
