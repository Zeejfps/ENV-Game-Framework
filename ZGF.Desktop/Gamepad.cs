namespace ZGF.Desktop;

/// <summary>A button of a gamepad, named for its place on an Xbox controller. The triggers are buttons too, pressed
/// once pulled past halfway, so paging with them reads like any press; Guide is not among them, as XInput does not
/// report it and Steam takes it.</summary>
public enum GamepadButton
{
    A,
    B,
    X,
    Y,
    LeftBumper,
    RightBumper,

    /// <summary>The left of the two small buttons in the middle (⧉), Back on older pads.</summary>
    View,

    /// <summary>The right of the two small buttons in the middle (≡), Start on older pads.</summary>
    Menu,

    /// <summary>The left stick pressed in.</summary>
    LeftStick,

    /// <summary>The right stick pressed in.</summary>
    RightStick,
    DpadUp,
    DpadRight,
    DpadDown,
    DpadLeft,
    LeftTrigger,
    RightTrigger,
}

/// <summary>One of a gamepad's two sticks.</summary>
public enum GamepadStick
{
    Left,
    Right,
}

/// <summary>A set of <see cref="GamepadButton"/>s, held as bits.</summary>
public readonly record struct GamepadButtons
{
    private const int Count = (int)GamepadButton.RightTrigger + 1;

    private readonly ushort _bits;

    private GamepadButtons(ushort bits) => _bits = bits;

    /// <summary>No button.</summary>
    public static GamepadButtons None => default;

    /// <summary>The set of <paramref name="buttons"/>.</summary>
    public static GamepadButtons Of(params ReadOnlySpan<GamepadButton> buttons)
    {
        var set = None;
        foreach (var button in buttons)
            set = set.With(button);
        return set;
    }

    public bool IsEmpty => _bits == 0;

    public bool Contains(GamepadButton button) => (_bits & Bit(button)) != 0;

    /// <summary>This set with <paramref name="button"/> in it.</summary>
    public GamepadButtons With(GamepadButton button) => new((ushort)(_bits | Bit(button)));

    /// <summary>This set without <paramref name="button"/>.</summary>
    public GamepadButtons Without(GamepadButton button) => new((ushort)(_bits & ~Bit(button)));

    /// <summary>The buttons in either set.</summary>
    public GamepadButtons Union(GamepadButtons other) => new((ushort)(_bits | other._bits));

    /// <summary>The buttons in both sets.</summary>
    public GamepadButtons Intersect(GamepadButtons other) => new((ushort)(_bits & other._bits));

    /// <summary>The buttons of this set that are not in <paramref name="other"/>.</summary>
    public GamepadButtons Except(GamepadButtons other) => new((ushort)(_bits & ~other._bits));

    private static int Bit(GamepadButton button)
    {
        var index = (int)button;
        if (index is < 0 or >= Count)
            throw new ArgumentOutOfRangeException(nameof(button), button, "Not a gamepad button.");
        return 1 << index;
    }

    public override string ToString()
    {
        if (IsEmpty) return "None";
        var names = new List<string>();
        for (var button = GamepadButton.A; button <= GamepadButton.RightTrigger; button++)
        {
            if (Contains(button))
                names.Add(button.ToString());
        }
        return string.Join(", ", names);
    }
}

/// <summary>What the gamepads hold at one moment, every pad connected merged into one, as the UI does not care which
/// pressed: the buttons held and the axes, the sticks from -1 to 1 (Y down, as the UI's), the triggers from 0 at rest
/// to 1 pulled all the way. <see cref="Disconnected"/>, the default, while no pad is connected, which holds nothing.
/// Values are raw: no dead zone is applied.</summary>
public readonly record struct GamepadState
{
    private GamepadState(GamepadButtons held, float leftX, float leftY, float rightX, float rightY, float leftTrigger, float rightTrigger)
    {
        IsConnected = true;
        Held = held;
        LeftX = Stick(leftX);
        LeftY = Stick(leftY);
        RightX = Stick(rightX);
        RightY = Stick(rightY);
        LeftTrigger = Trigger(leftTrigger);
        RightTrigger = Trigger(rightTrigger);
    }

    /// <summary>No pad connected.</summary>
    public static GamepadState Disconnected => default;

    /// <summary>A pad connected, holding <paramref name="held"/> with its axes where given: sticks kept to -1..1 and
    /// triggers to 0..1, anything not a number at rest.</summary>
    public static GamepadState Connected(GamepadButtons held = default, float leftX = 0f, float leftY = 0f, float rightX = 0f,
        float rightY = 0f, float leftTrigger = 0f, float rightTrigger = 0f) =>
        new(held, leftX, leftY, rightX, rightY, leftTrigger, rightTrigger);

    public bool IsConnected { get; }

    /// <summary>The buttons held down. A trigger is here only where the pad reports it as a button; one read as an
    /// axis is in <see cref="LeftTrigger"/> and <see cref="RightTrigger"/>.</summary>
    public GamepadButtons Held { get; }

    public float LeftX { get; }
    public float LeftY { get; }
    public float RightX { get; }
    public float RightY { get; }
    public float LeftTrigger { get; }
    public float RightTrigger { get; }

    public bool IsDown(GamepadButton button) => Held.Contains(button);

    /// <summary>This state with <paramref name="button"/> held or let go of, connected.</summary>
    public GamepadState WithButton(GamepadButton button, bool down) => new(down ? Held.With(button) : Held.Without(button),
        LeftX, LeftY, RightX, RightY, LeftTrigger, RightTrigger);

    /// <summary>This state with <paramref name="stick"/> at <paramref name="x"/>, <paramref name="y"/>, connected.</summary>
    public GamepadState WithStick(GamepadStick stick, float x, float y) => stick switch
    {
        GamepadStick.Left => new(Held, x, y, RightX, RightY, LeftTrigger, RightTrigger),
        GamepadStick.Right => new(Held, LeftX, LeftY, x, y, LeftTrigger, RightTrigger),
        _ => throw new ArgumentOutOfRangeException(nameof(stick), stick, "Not a gamepad stick."),
    };

    /// <summary>This state with the triggers pulled to <paramref name="left"/> and <paramref name="right"/>, connected.</summary>
    public GamepadState WithTriggers(float left, float right) => new(Held, LeftX, LeftY, RightX, RightY, left, right);

    /// <summary>This state and <paramref name="other"/>'s as one pad: the buttons either holds, and each axis the one
    /// further from rest. Connected when either is.</summary>
    public GamepadState MergedWith(GamepadState other)
    {
        if (!other.IsConnected) return this;
        if (!IsConnected) return other;
        return new GamepadState(Held.Union(other.Held), Further(LeftX, other.LeftX), Further(LeftY, other.LeftY),
            Further(RightX, other.RightX), Further(RightY, other.RightY), Further(LeftTrigger, other.LeftTrigger),
            Further(RightTrigger, other.RightTrigger));
    }

    private static float Further(float a, float b) => MathF.Abs(b) > MathF.Abs(a) ? b : a;

    private static float Stick(float value) => float.IsNaN(value) ? 0f : Math.Clamp(value, -1f, 1f);

    private static float Trigger(float value) => float.IsNaN(value) ? 0f : Math.Clamp(value, 0f, 1f);
}
