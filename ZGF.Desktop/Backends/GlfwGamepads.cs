using GLFW;

namespace ZGF.Desktop.Backends;

/// <summary>Reads every joystick GLFW knows as a gamepad, through its SDL mapping, each with its identity: its mapping's
/// name and its GUID, read once while it stays connected. Call it on the main thread, as GLFW asks of its joystick
/// functions. A slot with nothing connected costs a flag check; GLFW sets up joystick support on the first call. Every
/// call is blittable or reads a returned pointer as UTF-8 (<see cref="Glfw.GetGamepadName"/>,
/// <see cref="Glfw.GetJoystickGuid"/>), so nothing is marshalled by reflection under Native AOT.</summary>
internal sealed class GlfwGamepads
{
    /// <summary>GLFW_JOYSTICK_LAST + 1.</summary>
    private const int Slots = 16;

    private readonly GamepadIdentity?[] _identities = new GamepadIdentity?[Slots];
    private readonly List<GamepadReading> _readings = new();

    /// <summary>The pads connected now, by slot; the list is reused, valid until the next call.</summary>
    public IReadOnlyList<GamepadReading> Read()
    {
        _readings.Clear();
        for (var slot = 0; slot < Slots; slot++)
        {
            if (!Glfw.GetGamepadState(slot, out var pad))
            {
                _identities[slot] = null;
                continue;
            }
            var identity = _identities[slot] ??= IdentityOf(slot);
            _readings.Add(new GamepadReading(new ConnectedGamepad(slot, identity), FromGlfw(pad)));
        }
        return _readings;
    }

    private static GamepadIdentity IdentityOf(int slot)
    {
        var joystick = (Joystick)slot;
        return new GamepadIdentity(Glfw.GetGamepadName(joystick) ?? "", Glfw.GetJoystickGuid(joystick) ?? "");
    }

    /// <summary>A pad as GLFW reads it: its triggers from -1 at rest to 1, made 0 to 1. Guide is left out.</summary>
    private static GamepadState FromGlfw(in GamePadState pad)
    {
        var held = GamepadButtons.None;
        Hold(ref held, pad, GamePadButton.A, GamepadButton.A);
        Hold(ref held, pad, GamePadButton.B, GamepadButton.B);
        Hold(ref held, pad, GamePadButton.X, GamepadButton.X);
        Hold(ref held, pad, GamePadButton.Y, GamepadButton.Y);
        Hold(ref held, pad, GamePadButton.LeftBumper, GamepadButton.LeftBumper);
        Hold(ref held, pad, GamePadButton.RightBumper, GamepadButton.RightBumper);
        Hold(ref held, pad, GamePadButton.Back, GamepadButton.View);
        Hold(ref held, pad, GamePadButton.Start, GamepadButton.Menu);
        Hold(ref held, pad, GamePadButton.LeftThumb, GamepadButton.LeftStick);
        Hold(ref held, pad, GamePadButton.RightThumb, GamepadButton.RightStick);
        Hold(ref held, pad, GamePadButton.DpadUp, GamepadButton.DpadUp);
        Hold(ref held, pad, GamePadButton.DpadRight, GamepadButton.DpadRight);
        Hold(ref held, pad, GamePadButton.DpadDown, GamepadButton.DpadDown);
        Hold(ref held, pad, GamePadButton.DpadLeft, GamepadButton.DpadLeft);
        return GamepadState.Connected(held,
            pad.GetAxis(GamePadAxis.LeftX), pad.GetAxis(GamePadAxis.LeftY),
            pad.GetAxis(GamePadAxis.RightX), pad.GetAxis(GamePadAxis.RightY),
            Trigger(pad.GetAxis(GamePadAxis.LeftTrigger)), Trigger(pad.GetAxis(GamePadAxis.RightTrigger)));
    }

    private static void Hold(ref GamepadButtons held, in GamePadState pad, GamePadButton from, GamepadButton to)
    {
        if (pad.GetButtonState(from) == InputState.Press)
            held = held.With(to);
    }

    private static float Trigger(float axis) => (axis + 1f) / 2f;
}
