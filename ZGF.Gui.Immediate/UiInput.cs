using System.Runtime.InteropServices;
using System.Text;
using ZGF.Desktop;
using ZGF.Desktop.Input;
using ZGF.Geometry;
using ZGF.KeyboardModule;

namespace ZGF.Gui.Immediate;

public enum PointerButton
{
    Left,
    Right,
    Middle,
    Back,
    Forward,
}

public readonly record struct KeyStroke(KeyboardKey Key, bool IsRepeat, KeyModifiers Modifiers);

/// <summary>This frame's key presses, in order. <c>foreach</c> over it allocates nothing.</summary>
public readonly struct KeyStrokes
{
    private readonly List<KeyStroke> _keys;

    internal KeyStrokes(List<KeyStroke> keys) => _keys = keys;

    public int Count => _keys.Count;

    public KeyStroke this[int index] => _keys[index];

    public ReadOnlySpan<KeyStroke> AsSpan() => CollectionsMarshal.AsSpan(_keys);

    public ReadOnlySpan<KeyStroke>.Enumerator GetEnumerator() => AsSpan().GetEnumerator();
}

/// <summary>A gamepad button going down, or repeating while held, as <see cref="UiInput.Gamepad"/> lists it.</summary>
public readonly record struct GamepadStroke(GamepadButton Button, bool IsRepeat);

/// <summary>This frame's gamepad strokes, in order. <c>foreach</c> over it allocates nothing.</summary>
public readonly struct GamepadStrokes
{
    private readonly List<GamepadStroke> _strokes;

    internal GamepadStrokes(List<GamepadStroke> strokes) => _strokes = strokes;

    public int Count => _strokes.Count;

    public GamepadStroke this[int index] => _strokes[index];

    public ReadOnlySpan<GamepadStroke> AsSpan() => CollectionsMarshal.AsSpan(_strokes);

    public ReadOnlySpan<GamepadStroke>.Enumerator GetEnumerator() => AsSpan().GetEnumerator();
}

/// <summary>What the user last worked the app with, as <see cref="UiInput.LastDevice"/> says.</summary>
public enum InputDevice
{
    /// <summary>A mouse, trackpad or pen: pressed, moved or scrolled.</summary>
    Pointer,

    /// <summary>A key pressed, or text typed.</summary>
    Keyboard,

    /// <summary>A gamepad's button pressed, or a stick moved past its dead zone.</summary>
    Gamepad,
}

/// <summary>Everything that happened since the previous frame, plus the held state that carries
/// across frames. Coordinates are UI points, origin top-left.</summary>
public sealed class UiInput
{
    internal const int ButtonCount = 5;

    private readonly bool[] _down = new bool[ButtonCount];
    private readonly bool[] _pressed = new bool[ButtonCount];
    private readonly bool[] _released = new bool[ButtonCount];
    private readonly bool[] _cancelled = new bool[ButtonCount];
    private readonly List<KeyStroke> _keys = new();
    private readonly List<KeyStroke> _releasedKeys = new();
    private readonly StringBuilder _text = new();
    private readonly List<string> _droppedFiles = new();
    private readonly List<GamepadStroke> _gamepad = new();

    /// <summary>The buttons whose strokes were taken this frame to be acted on, and those refused; see
    /// <see cref="GamepadUsed"/>.</summary>
    private GamepadButtons _gamepadTaken;
    private GamepadButtons _gamepadRefused;
    private readonly List<GamepadStroke> _releasedGamepad = new();
    private GamepadButtons _gamepadDown;

    /// <summary>The pads as last read, raw: what is handed to whatever the pad is given away to.</summary>
    private GamepadState _gamepadState;

    public PointF Pointer { get; private set; } = Offscreen;

    /// <summary>How far the pointer moved since the previous frame, in UI points: what steers while the pointer
    /// is locked, when <see cref="Pointer"/> no longer says where it is on the screen.</summary>
    public PointF PointerMotion { get; private set; }

    /// <summary>Whether the pointer is locked to the window this frame, as <see cref="Ui.LockPointer"/> asks: hidden,
    /// moving without bound, read through <see cref="PointerMotion"/>. It stays unlocked while the app is behind
    /// another.</summary>
    public bool PointerLocked { get; private set; }
    public float ScrollX { get; private set; }
    public float ScrollY { get; private set; }

    /// <summary>Whether a swipe on a trackpad began this frame: the fingers scrolled for the first time since they
    /// touched down, or since the system's coast after the swipe before, so what they scroll now is a new swipe, not
    /// the last one going on. Only macOS says; elsewhere, and for a wheel, it is never true, and a new swipe can only
    /// be told by the scroll pausing.</summary>
    public bool ScrollBegan { get; private set; }

    /// <summary>Whether this frame's scroll came only from the coast the system adds after the fingers leave a
    /// trackpad, which nothing the user does now drives. Only macOS says; elsewhere it is never true.</summary>
    public bool ScrollCoasting { get; private set; }

    /// <summary>How much trackpad pinches magnified since the previous frame, together: the fraction to grow by (0.1 a
    /// tenth larger, negative smaller), each pinch event's added. Only macOS reports pinches; elsewhere, and with no
    /// pinch, it is 0. <see cref="Pointer"/> is where the fingers pinched.</summary>
    public float Magnify { get; private set; }

    /// <summary>Whether the last scroll, in whichever frame, was the system's coast, which a swipe of the fingers
    /// after it begins anew.</summary>
    private bool _lastScrollCoasted;

    private bool _scrolled;
    public KeyModifiers Modifiers { get; private set; }
    public string Text { get; private set; } = "";
    public KeyStrokes Keys => new(_keys);

    /// <summary>This frame's key releases, in order, for what follows a key while it is held; most
    /// widgets want only <see cref="Keys"/>.</summary>
    public KeyStrokes ReleasedKeys => new(_releasedKeys);
    public bool HasEvents { get; private set; }

    /// <summary>This frame's gamepad presses and repeats, in order: a button going down, and the d-pad (the left stick's
    /// included), bumpers and triggers repeating while held. Every pad connected counts as one.</summary>
    public GamepadStrokes Gamepad => new(_gamepad);

    /// <summary>This frame's gamepad releases, in order; most widgets want only <see cref="Gamepad"/>.</summary>
    public GamepadStrokes ReleasedGamepad => new(_releasedGamepad);

    /// <summary>Where the right stick points, each axis from -1 to 1 (Y down), its dead zone taken out: what scrolls.
    /// Held across frames while the stick is; zero at rest, and while the pad is given away
    /// (<see cref="Ui.YieldGamepad"/>).</summary>
    public PointF GamepadScroll => GamepadWithheld ? default : _gamepadScroll;

    private PointF _gamepadScroll;

    /// <summary>Whether a gamepad is connected, given away or not: not input, so it is never withheld.</summary>
    public bool GamepadConnected => _gamepadState.IsConnected;

    /// <summary>The pads connected that count, by slot: every one, but Valve's own hardware while Steam's virtual pad,
    /// which presents it, is connected too (<see cref="GamepadReadings.Counts"/>). Carried across frames; given away or
    /// not, as it is not input.</summary>
    public IReadOnlyList<ConnectedGamepad> Gamepads { get; private set; } = Array.Empty<ConnectedGamepad>();

    /// <summary>The pad among <see cref="Gamepads"/> used last: the last to press a button, pull a trigger or lean a
    /// stick past its dead zone, else the first connected; null while none is. Carried across frames, as
    /// <see cref="LastDevice"/> is, and followed while the pad is given away, for prompts that look like the pad in
    /// hand.</summary>
    public ConnectedGamepad? ActiveGamepad { get; private set; }

    /// <summary>The pads as last read, raw, the buttons held as the UI sees them (the d-pad with the left stick's
    /// directions, the triggers past halfway) and the right stick without its dead zone, withheld or not: what
    /// <see cref="Ui.YieldGamepad"/> hands to what the pad is given to.</summary>
    internal GivenGamepad GamepadUnderneath => new(_gamepadState, _gamepadDown, _gamepadScroll);

    /// <summary>Whether this frame's gamepad input is kept from the UI, as <see cref="Ui.YieldGamepad"/> asks: no
    /// strokes, nothing held and the stick at rest, though <see cref="LastDevice"/> still follows the pad.</summary>
    internal bool GamepadWithheld { get; private set; }

    /// <summary>Whichever of the pointer, the keyboard and a gamepad was used last, carried across frames: for showing
    /// what suits it, such as a focus ring while the pointer is not in use.</summary>
    public InputDevice LastDevice { get; private set; }

    /// <summary>The IME composition in flight, kept across frames until the platform replaces or
    /// ends it. It is not entered text: what the user commits arrives on <see cref="Text"/>.</summary>
    public PreeditText Composition { get; private set; } = PreeditText.Empty;

    /// <summary>The paths of the files and folders dropped on the window since the previous frame, in
    /// the order the platform listed them; <see cref="Pointer"/> is where they landed.</summary>
    public IReadOnlyList<string> DroppedFiles => _droppedFiles;

    /// <summary>The paths in <see cref="DroppedFiles"/>; removes them, so nothing that reads the input
    /// afterwards sees them.</summary>
    public IReadOnlyList<string> TakeDroppedFiles()
    {
        if (_droppedFiles.Count == 0) return Array.Empty<string>();
        var taken = _droppedFiles.ToArray();
        _droppedFiles.Clear();
        return taken;
    }

    /// <summary>The platform asked open popups to close since the previous frame: the app lost
    /// focus, or a press landed outside every part of the app a frame sees.</summary>
    public bool PopupsDismissed { get; private set; }

    /// <summary>Whether one of the app's windows has the platform's focus. While it does not, the
    /// app is behind another, so nothing should pop up over that one.</summary>
    public bool IsForeground { get; private set; } = true;

    /// <summary>Whether the app's main window is minimized to the dock or taskbar, out of sight.</summary>
    public bool IsMinimized { get; private set; }

    public bool IsDown(PointerButton button) => _down[(int)button];
    /// <summary>Whether <paramref name="button"/> went down this frame, wherever the pointer is —
    /// the app-wide hook for <see cref="PointerButton.Back"/>/<see cref="PointerButton.Forward"/>
    /// navigation. <see cref="Interaction.ClickedWith"/> answers only for the element under the pointer.</summary>
    public bool WasPressed(PointerButton button) => _pressed[(int)button];
    public bool WasReleased(PointerButton button) => _released[(int)button];

    /// <summary>True when the release this frame came from the app losing focus rather than the
    /// user: it ends drags but must not click or pick anything.</summary>
    public bool WasCancelled(PointerButton button) => _cancelled[(int)button];

    internal bool AnyDown => Array.IndexOf(_down, true) >= 0;

    internal bool AnyReleased => Array.IndexOf(_released, true) >= 0;

    /// <summary>True while a button is down and on the frame one comes up: the window keeps following
    /// the pointer outside it, so a drag ends where the pointer let go rather than off-screen.</summary>
    internal bool FollowsPointerOutside => AnyDown || AnyReleased;

    public bool IsKeyPressed(KeyboardKey key)
    {
        foreach (var stroke in _keys)
        {
            if (stroke.Key == key)
                return true;
        }
        return false;
    }

    /// <summary>Whether <paramref name="key"/> was pressed this frame; removes it, so nothing
    /// that reads the input afterwards sees it. Don't call it while iterating <see cref="Keys"/>.</summary>
    public bool TakeKey(KeyboardKey key)
    {
        var taken = false;
        for (var i = _keys.Count - 1; i >= 0; i--)
        {
            if (_keys[i].Key != key) continue;
            _keys.RemoveAt(i);
            taken = true;
        }
        return taken;
    }

    /// <summary>Removes stroke <paramref name="index"/> of <see cref="Keys"/>, so nothing that reads
    /// the input afterwards sees it; the strokes after it move down one.</summary>
    public void TakeKeyAt(int index) => _keys.RemoveAt(index);

    /// <summary>Removes the gamepad stroke at <paramref name="index"/> of <see cref="Gamepad"/>, so nothing that
    /// reads the input afterwards sees it; the strokes after it move down one.</summary>
    public void TakeGamepadAt(int index)
    {
        _gamepadTaken = _gamepadTaken.With(_gamepad[index].Button);
        _gamepad.RemoveAt(index);
    }

    /// <summary>Removes the gamepad stroke at <paramref name="index"/> of <see cref="Gamepad"/> without acting on it, as
    /// <see cref="RefuseGamepad"/> does.</summary>
    public void RefuseGamepadAt(int index)
    {
        _gamepadRefused = _gamepadRefused.With(_gamepad[index].Button);
        _gamepad.RemoveAt(index);
    }

    /// <summary>Whether gamepad <paramref name="button"/> went down or repeated this frame where it <paramref name="acts"/>;
    /// its strokes are removed either way, taken (<see cref="TakeGamepad(GamepadButton)"/>) where it acts and refused
    /// (<see cref="RefuseGamepad"/>), answering false, where it does not, as a bumper with no tab that way.</summary>
    public bool TakeGamepad(GamepadButton button, bool acts)
    {
        if (acts)
            return TakeGamepad(button);
        RefuseGamepad(button);
        return false;
    }

    /// <summary>Whether gamepad <paramref name="button"/> went down or repeated this frame; removes its strokes, as
    /// <see cref="TakeGamepad"/> does, but as refused, not used: nothing after sees them, and <see cref="GamepadUsed"/>
    /// does not count them. For a stroke kept from what reads after without anything happening, as the d-pad at an end
    /// that holds focus, or a route that blocks it.</summary>
    public bool RefuseGamepad(GamepadButton button)
    {
        var refused = false;
        for (var i = _gamepad.Count - 1; i >= 0; i--)
        {
            if (_gamepad[i].Button != button) continue;
            RefuseGamepadAt(i);
            refused = true;
        }
        return refused;
    }

    /// <summary>The buttons whose strokes something took this frame to act on them, through <see cref="TakeGamepad"/>,
    /// <see cref="TakeGamepadAt"/>, <see cref="TakeActivate"/>, <see cref="TakeCancel"/> or
    /// <see cref="TakeContextMenuKeys"/>; those only refused (<see cref="RefuseGamepad"/>) are not among them, nor those
    /// nothing took.</summary>
    public GamepadButtons GamepadUsed => _gamepadTaken.Except(_gamepadRefused);

    /// <summary>Whether gamepad <paramref name="button"/> is held down. Every pad connected counts as one.</summary>
    public bool IsGamepadDown(GamepadButton button) => !GamepadWithheld && _gamepadDown.Contains(button);

    /// <summary>Whether gamepad <paramref name="button"/> went down or repeated this frame.</summary>
    public bool IsGamepadPressed(GamepadButton button)
    {
        foreach (var stroke in _gamepad)
        {
            if (stroke.Button == button)
                return true;
        }
        return false;
    }

    /// <summary>Whether gamepad <paramref name="button"/> went down or repeated this frame; removes its strokes, so
    /// nothing that reads the input afterwards sees them. Don't call it while iterating <see cref="Gamepad"/>.</summary>
    public bool TakeGamepad(GamepadButton button)
    {
        var taken = false;
        for (var i = _gamepad.Count - 1; i >= 0; i--)
        {
            if (_gamepad[i].Button != button) continue;
            TakeGamepadAt(i);
            taken = true;
        }
        return taken;
    }

    /// <summary>Whether the user asked to activate what has focus this frame: Enter, Space or a gamepad's A. Takes
    /// them all, as <see cref="TakeKey"/> does. A widget that takes text keeps Space as a character and Enter as its
    /// own, and does not ask.</summary>
    public bool TakeActivate()
    {
        var enter = TakeKey(KeyboardKey.Enter);
        var space = TakeKey(KeyboardKey.Space);
        var a = TakeGamepad(GamepadButton.A);
        return enter || space || a;
    }

    /// <summary>Whether the user asked to back out this frame: Escape or a gamepad's B. Takes them both, as
    /// <see cref="TakeKey"/> does. A widget that takes text asks for Escape alone.</summary>
    public bool TakeCancel()
    {
        var escape = TakeKey(KeyboardKey.Escape);
        var b = TakeGamepad(GamepadButton.B);
        return escape || b;
    }

    /// <summary>Whether the user asked for the context menu of what has focus this frame, without the pointer: the
    /// keyboard's menu key, Shift+F10, or a gamepad's Menu. Takes them, leaving F10 without Shift.</summary>
    public bool TakeContextMenuKeys()
    {
        var taken = false;
        for (var i = _keys.Count - 1; i >= 0; i--)
        {
            if (!IsContextMenuKey(_keys[i])) continue;
            _keys.RemoveAt(i);
            taken = true;
        }
        var menu = TakeGamepad(GamepadButton.Menu);
        return taken || menu;
    }

    private static bool IsContextMenuKey(KeyStroke stroke) =>
        stroke.Key == KeyboardKey.Menu || (stroke.Key == KeyboardKey.F10 && (stroke.Modifiers & KeyModifiers.Shift) != 0);

    internal static PointF Offscreen => new(float.MinValue, float.MinValue);

    internal void MovePointer(PointF point)
    {
        if (Pointer == point) return;
        if (Pointer != Offscreen && point != Offscreen)
            PointerMotion = new PointF(PointerMotion.X + point.X - Pointer.X, PointerMotion.Y + point.Y - Pointer.Y);
        Pointer = point;
        if (point != Offscreen)
            LastDevice = InputDevice.Pointer;
        HasEvents = true;
    }

    internal void LockPointer(bool locked)
    {
        if (PointerLocked == locked) return;
        PointerLocked = locked;
        HasEvents = true;
    }

    internal void Button(int glfwButton, InputAction action, KeyModifiers modifiers)
    {
        if (glfwButton is < 0 or >= ButtonCount) return;
        Modifiers = modifiers;
        if (action == InputAction.Press)
        {
            _down[glfwButton] = true;
            _pressed[glfwButton] = true;
            LastDevice = InputDevice.Pointer;
        }
        else if (action == InputAction.Release)
        {
            _down[glfwButton] = false;
            _released[glfwButton] = true;
        }
        HasEvents = true;
    }

    internal void Key(KeyboardKey key, InputAction action, KeyModifiers modifiers)
    {
        Modifiers = modifiers;
        if (action == InputAction.Release)
        {
            _releasedKeys.Add(new KeyStroke(key, false, modifiers));
        }
        else
        {
            _keys.Add(new KeyStroke(key, action == InputAction.Repeat, modifiers));
            LastDevice = InputDevice.Keyboard;
        }
        HasEvents = true;
    }

    /// <summary>Gamepad <paramref name="button"/> went down, repeated or came up; a press or release that changes
    /// nothing held is dropped.</summary>
    internal void GamepadAction(GamepadButton button, InputAction action)
    {
        switch (action)
        {
            case InputAction.Press:
                if (_gamepadDown.Contains(button)) return;
                _gamepadDown = _gamepadDown.With(button);
                _gamepad.Add(new GamepadStroke(button, false));
                break;
            case InputAction.Repeat:
                if (!_gamepadDown.Contains(button)) return;
                _gamepad.Add(new GamepadStroke(button, true));
                break;
            case InputAction.Release:
                if (!_gamepadDown.Contains(button)) return;
                _gamepadDown = _gamepadDown.Without(button);
                _releasedGamepad.Add(new GamepadStroke(button, false));
                HasEvents = true;
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, "Not an input action.");
        }
        LastDevice = InputDevice.Gamepad;
        HasEvents = true;
    }

    /// <summary>The pads that count are now <paramref name="pads"/>, <paramref name="active"/> the one used last; a frame
    /// is due when either changed.</summary>
    internal void ReadGamepads(IReadOnlyList<ConnectedGamepad> pads, ConnectedGamepad? active)
    {
        if (active != ActiveGamepad)
        {
            ActiveGamepad = active;
            HasEvents = true;
        }
        if (Gamepads.SequenceEqual(pads)) return;
        Gamepads = pads.ToArray();
        HasEvents = true;
    }

    /// <summary>The pads now read <paramref name="state"/>, raw.</summary>
    internal void ReadGamepad(GamepadState state) => _gamepadState = state;

    /// <summary>The right stick now points at <paramref name="scroll"/>, its dead zone taken out.</summary>
    internal void ScrollGamepad(PointF scroll)
    {
        if (scroll != default)
            UseGamepad();
        if (_gamepadScroll == scroll) return;
        _gamepadScroll = scroll;
        HasEvents = true;
    }

    /// <summary>Keeps this frame's gamepad input from the UI: its strokes go, and what is held and the stick read as
    /// at rest. What is held is kept underneath, so the next frame carries it on and releases still match.</summary>
    internal void WithholdGamepad()
    {
        _gamepad.Clear();
        _gamepadTaken = GamepadButtons.None;
        _gamepadRefused = GamepadButtons.None;
        _releasedGamepad.Clear();
        GamepadWithheld = true;
    }

    /// <summary>A gamepad was used without a stroke, as a stick moved past its dead zone.</summary>
    internal void UseGamepad()
    {
        if (LastDevice == InputDevice.Gamepad) return;
        LastDevice = InputDevice.Gamepad;
        HasEvents = true;
    }

    internal void Character(uint codePoint)
    {
        if (!Rune.IsValid(codePoint)) return;
        Span<char> units = stackalloc char[2];
        var count = new Rune(codePoint).EncodeToUtf16(units);
        _text.Append(units[..count]);
        LastDevice = InputDevice.Keyboard;
        HasEvents = true;
    }

    internal void Compose(PreeditText preedit)
    {
        Composition = preedit;
        HasEvents = true;
    }

    /// <param name="gesture">Where the fingers on a trackpad are in their swipe, as the platform said.</param>
    /// <param name="momentum">Where the system's coast after the swipe is; not <see cref="ScrollPhase.None"/>
    /// for a scroll it sent rather than the fingers.</param>
    internal void Scroll(double x, double y, ScrollPhase gesture = ScrollPhase.None, ScrollPhase momentum = ScrollPhase.None)
    {
        ScrollX += (float)x;
        ScrollY += (float)y;
        var coast = momentum != ScrollPhase.None;
        if (!coast && (gesture == ScrollPhase.Began || (gesture != ScrollPhase.None && _lastScrollCoasted)))
            ScrollBegan = true;
        ScrollCoasting = coast && (!_scrolled || ScrollCoasting);
        _scrolled = true;
        _lastScrollCoasted = coast;
        LastDevice = InputDevice.Pointer;
        HasEvents = true;
    }

    internal void Pinch(double magnification)
    {
        Magnify += (float)magnification;
        LastDevice = InputDevice.Pointer;
        HasEvents = true;
    }

    internal void DropFiles(IReadOnlyList<string> paths)
    {
        _droppedFiles.AddRange(paths);
        HasEvents = true;
    }

    internal void SetForeground(bool foreground)
    {
        if (IsForeground == foreground) return;
        IsForeground = foreground;
        HasEvents = true;
    }

    internal void SetMinimized(bool minimized)
    {
        if (IsMinimized == minimized) return;
        IsMinimized = minimized;
        HasEvents = true;
    }

    internal void DismissPopups()
    {
        PopupsDismissed = true;
        HasEvents = true;
    }

    /// <summary>Lets go of <paramref name="button"/> if it is down, as a cancelled release: drags end, and nothing it was
    /// pressed on is clicked.</summary>
    internal void CancelButton(PointerButton button)
    {
        var i = (int)button;
        if (!_down[i]) return;
        _down[i] = false;
        _released[i] = true;
        _cancelled[i] = true;
        HasEvents = true;
    }

    internal void ReleaseAll()
    {
        for (var i = 0; i < ButtonCount; i++)
        {
            if (!_down[i]) continue;
            _down[i] = false;
            _released[i] = true;
            _cancelled[i] = true;
        }
        Modifiers = KeyModifiers.None;
        HasEvents = true;
    }

    internal void CopyPointerFrom(UiInput source)
    {
        Array.Copy(source._down, _down, ButtonCount);
        Array.Copy(source._pressed, _pressed, ButtonCount);
        Array.Copy(source._released, _released, ButtonCount);
        Array.Copy(source._cancelled, _cancelled, ButtonCount);
        ClearKeysTextAndDrops();
        Pointer = source.Pointer;
        ScrollX = source.ScrollX;
        ScrollY = source.ScrollY;
        ScrollBegan = source.ScrollBegan;
        ScrollCoasting = source.ScrollCoasting;
        Magnify = source.Magnify;
        Modifiers = source.Modifiers;
        IsForeground = source.IsForeground;
        IsMinimized = source.IsMinimized;
        PopupsDismissed = source.PopupsDismissed;
        LastDevice = source.LastDevice;
        Gamepads = source.Gamepads;
        ActiveGamepad = source.ActiveGamepad;
        HasEvents = source.HasEvents;
    }

    internal void CopyInertFrom(UiInput source)
    {
        CopyPointerFrom(source);
        Array.Clear(_down);
        Array.Clear(_pressed);
        Array.Clear(_released);
        Array.Clear(_cancelled);
        Pointer = Offscreen;
        ScrollX = 0;
        ScrollY = 0;
        ScrollBegan = false;
        ScrollCoasting = false;
        Magnify = 0;
        Modifiers = KeyModifiers.None;
    }

    internal void Seal() => Text = _text.Length == 0 ? "" : _text.ToString();

    internal void BeginAfter(UiInput previous)
    {
        Array.Copy(previous._down, _down, ButtonCount);
        Array.Clear(_pressed);
        Array.Clear(_released);
        Array.Clear(_cancelled);
        ClearKeysTextAndDrops();
        Composition = previous.Composition;
        _gamepadDown = previous._gamepadDown;
        _gamepadScroll = previous._gamepadScroll;
        _gamepadState = previous._gamepadState;
        GamepadWithheld = false;
        LastDevice = previous.LastDevice;
        Gamepads = previous.Gamepads;
        ActiveGamepad = previous.ActiveGamepad;
        Pointer = previous.Pointer;
        PointerMotion = default;
        PointerLocked = previous.PointerLocked;
        Modifiers = previous.Modifiers;
        IsForeground = previous.IsForeground;
        IsMinimized = previous.IsMinimized;
        ScrollX = 0;
        ScrollY = 0;
        ScrollBegan = false;
        ScrollCoasting = false;
        Magnify = 0;
        _scrolled = false;
        _lastScrollCoasted = previous._lastScrollCoasted;
        PopupsDismissed = false;
        HasEvents = false;
    }

    /// <summary>Clears what only the focus takes: keys, text, drops and the gamepad, whose strokes, held buttons and
    /// stick go where focus is.</summary>
    private void ClearKeysTextAndDrops()
    {
        _droppedFiles.Clear();
        _keys.Clear();
        _releasedKeys.Clear();
        _gamepad.Clear();
        _gamepadTaken = GamepadButtons.None;
        _gamepadRefused = GamepadButtons.None;
        _releasedGamepad.Clear();
        _gamepadDown = GamepadButtons.None;
        _gamepadScroll = default;
        _gamepadState = default;
        _text.Clear();
        Text = "";
        Composition = PreeditText.Empty;
    }
}
