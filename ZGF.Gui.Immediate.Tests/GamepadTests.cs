using ZGF.Desktop;
using ZGF.Geometry;
using ZGF.Gui.Immediate.Widgets;
using ZGF.KeyboardModule;

namespace ZGF.Gui.Immediate.Tests;

public sealed class GamepadPollerTests
{
    private readonly GamepadPoller _poller = new();
    private UiInput _input = new();

    /// <summary>Reads <paramref name="state"/> at <paramref name="time"/> into a frame of its own, and returns it.</summary>
    private UiInput Read(GamepadState state, double time)
    {
        var next = new UiInput();
        next.BeginAfter(_input);
        _input = next;
        _poller.Read(state, time, _input);
        return _input;
    }

    private static GamepadState Holding(params GamepadButton[] buttons) => GamepadState.Connected(GamepadButtons.Of(buttons));

    private static GamepadStroke[] Strokes(UiInput input) => input.Gamepad.AsSpan().ToArray();

    [Fact]
    public void A_held_d_pad_presses_then_repeats_after_the_delay_and_every_interval_after()
    {
        var down = Holding(GamepadButton.DpadDown);

        Assert.Equal([new GamepadStroke(GamepadButton.DpadDown, false)], Strokes(Read(down, 0.0)));
        Assert.Empty(Strokes(Read(down, 0.39)));
        Assert.Equal([new GamepadStroke(GamepadButton.DpadDown, true)], Strokes(Read(down, 0.40)));
        Assert.Empty(Strokes(Read(down, 0.47)));
        Assert.Equal([new GamepadStroke(GamepadButton.DpadDown, true)], Strokes(Read(down, 0.481)));
        Assert.True(_input.IsGamepadDown(GamepadButton.DpadDown));

        var released = Read(GamepadState.Connected(), 0.5);
        Assert.Empty(Strokes(released));
        Assert.Equal([new GamepadStroke(GamepadButton.DpadDown, false)], released.ReleasedGamepad.AsSpan().ToArray());
        Assert.False(released.IsGamepadDown(GamepadButton.DpadDown));
    }

    [Fact]
    public void A_late_read_repeats_once_rather_than_catching_up()
    {
        var right = Holding(GamepadButton.RightBumper);
        Read(right, 0.0);

        Assert.Single(Strokes(Read(right, 1.0)));
        Assert.Empty(Strokes(Read(right, 1.05)));
        Assert.Single(Strokes(Read(right, 1.08)));
    }

    [Theory]
    [InlineData(GamepadButton.A)]
    [InlineData(GamepadButton.B)]
    [InlineData(GamepadButton.X)]
    [InlineData(GamepadButton.Y)]
    [InlineData(GamepadButton.Menu)]
    [InlineData(GamepadButton.View)]
    public void Face_and_middle_buttons_never_repeat(GamepadButton button)
    {
        var held = Holding(button);
        Assert.Single(Strokes(Read(held, 0.0)));

        Assert.Empty(Strokes(Read(held, 0.5)));
        Assert.Empty(Strokes(Read(held, 2.0)));
        Assert.True(_input.IsGamepadDown(button));
    }

    [Fact]
    public void The_left_stick_presses_a_direction_past_half_and_lets_go_below_a_third()
    {
        // Past the dead zone of 0.2, 0.65 is (0.65 - 0.2) / 0.8 = 0.5625 of the travel left.
        Assert.Empty(Strokes(Read(GamepadState.Connected(leftX: 0.59f), 0.0)));
        Assert.Equal([new GamepadStroke(GamepadButton.DpadRight, false)], Strokes(Read(GamepadState.Connected(leftX: 0.65f), 0.1)));

        // 0.55 is 0.4375: under the press line but over the release line, so it stays held.
        var holding = Read(GamepadState.Connected(leftX: 0.55f), 0.2);
        Assert.Empty(holding.ReleasedGamepad.AsSpan().ToArray());
        Assert.True(holding.IsGamepadDown(GamepadButton.DpadRight));

        // 0.45 is 0.3125, under 0.35.
        var let = Read(GamepadState.Connected(leftX: 0.45f), 0.3);
        Assert.Equal([new GamepadStroke(GamepadButton.DpadRight, false)], let.ReleasedGamepad.AsSpan().ToArray());
    }

    [Fact]
    public void The_left_stick_presses_only_the_direction_it_leans_furthest()
    {
        Assert.Equal([new GamepadStroke(GamepadButton.DpadUp, false)], Strokes(Read(GamepadState.Connected(leftX: -0.3f, leftY: -0.9f), 0.0)));
        Assert.Equal([new GamepadStroke(GamepadButton.DpadLeft, false)],
            Strokes(Read(GamepadState.Connected(leftX: -0.9f, leftY: 0f), 0.1)));
    }

    [Fact]
    public void The_left_stick_repeats_as_the_d_pad_does_and_is_one_with_it()
    {
        var both = GamepadState.Connected(GamepadButtons.Of(GamepadButton.DpadDown), leftY: 1f);
        Assert.Single(Strokes(Read(both, 0.0)));
        Assert.Equal([new GamepadStroke(GamepadButton.DpadDown, true)], Strokes(Read(both, 0.4)));

        var stickAlone = Read(GamepadState.Connected(leftY: 1f), 0.41);
        Assert.Empty(stickAlone.ReleasedGamepad.AsSpan().ToArray());
        Assert.True(stickAlone.IsGamepadDown(GamepadButton.DpadDown));
    }

    [Fact]
    public void A_trigger_is_a_button_pressed_past_half_that_repeats()
    {
        Assert.Empty(Strokes(Read(GamepadState.Connected(rightTrigger: 0.49f), 0.0)));
        Assert.Equal([new GamepadStroke(GamepadButton.RightTrigger, false)], Strokes(Read(GamepadState.Connected(rightTrigger: 0.6f), 0.1)));
        Assert.Equal([new GamepadStroke(GamepadButton.RightTrigger, true)], Strokes(Read(GamepadState.Connected(rightTrigger: 0.4f), 0.5)));

        var let = Read(GamepadState.Connected(rightTrigger: 0.3f), 0.6);
        Assert.Equal([new GamepadStroke(GamepadButton.RightTrigger, false)], let.ReleasedGamepad.AsSpan().ToArray());
    }

    [Theory]
    [InlineData(0.19f, 0f)]
    [InlineData(-0.2f, 0f)]
    [InlineData(0.6f, 0.5f)]
    [InlineData(1f, 1f)]
    [InlineData(-1f, -1f)]
    public void The_right_stick_scrolls_past_its_dead_zone_rescaled_to_its_full_travel(float raw, float scroll)
    {
        var input = Read(GamepadState.Connected(rightY: raw), 0.0);

        Assert.Equal(0f, input.GamepadScroll.X);
        Assert.Equal(scroll, input.GamepadScroll.Y, 4);
    }

    [Fact]
    public void A_stick_leaning_or_a_stroke_wants_a_frame_and_a_still_pad_does_not()
    {
        var input = new UiInput();
        var poller = new GamepadPoller();

        Assert.False(poller.Read(GamepadState.Disconnected, 0.0, input));
        Assert.False(poller.Read(GamepadState.Connected(), 0.0, input));
        Assert.True(poller.Read(Holding(GamepadButton.A), 0.1, input));
        Assert.False(poller.Read(Holding(GamepadButton.A), 0.2, input));
        Assert.True(poller.Read(Holding(GamepadButton.DpadUp), 0.3, input));
        Assert.False(poller.Read(Holding(GamepadButton.DpadUp), 0.5, input));
        Assert.True(poller.Read(Holding(GamepadButton.DpadUp), 0.7, input));
        Assert.True(poller.Read(GamepadState.Connected(rightX: 0.8f), 0.8, input));
        Assert.True(poller.Read(GamepadState.Connected(rightX: 0.8f), 0.9, input));
        Assert.False(poller.Read(GamepadState.Connected(), 1.0, input));
    }

    [Fact]
    public void Unplugging_the_pad_lets_go_of_what_it_held()
    {
        Read(GamepadState.Connected(GamepadButtons.Of(GamepadButton.A, GamepadButton.DpadLeft), rightY: 1f), 0.0);

        var gone = Read(GamepadState.Disconnected, 0.1);

        Assert.Equal(2, gone.ReleasedGamepad.Count);
        Assert.Equal(default, gone.GamepadScroll);
    }

    [Fact]
    public void A_button_let_go_of_by_going_behind_presses_again_only_once_released()
    {
        var a = Holding(GamepadButton.A);
        Read(a, 0.0);
        var next = new UiInput();
        next.BeginAfter(_input);
        _input = next;
        _poller.ReleaseAll(_input);
        Assert.Equal([new GamepadStroke(GamepadButton.A, false)], _input.ReleasedGamepad.AsSpan().ToArray());

        Assert.Empty(Strokes(Read(a, 1.0)));
        Assert.False(_input.IsGamepadDown(GamepadButton.A));
        Read(GamepadState.Connected(), 1.1);
        Assert.Equal([new GamepadStroke(GamepadButton.A, false)], Strokes(Read(a, 1.2)));
    }

    [Fact]
    public void Pads_merge_their_buttons_and_the_axis_furthest_from_rest()
    {
        var one = GamepadState.Connected(GamepadButtons.Of(GamepadButton.A), leftX: 0.3f, rightTrigger: 0.2f);
        var two = GamepadState.Connected(GamepadButtons.Of(GamepadButton.B), leftX: -0.8f, rightTrigger: 0.1f);

        var merged = one.MergedWith(two).MergedWith(GamepadState.Disconnected);

        Assert.True(merged.IsConnected);
        Assert.Equal(GamepadButtons.Of(GamepadButton.A, GamepadButton.B), merged.Held);
        Assert.Equal(-0.8f, merged.LeftX);
        Assert.Equal(0.2f, merged.RightTrigger);
        Assert.False(GamepadState.Disconnected.MergedWith(GamepadState.Disconnected).IsConnected);
    }

    [Fact]
    public void Axes_out_of_range_are_kept_to_it()
    {
        var state = GamepadState.Connected(leftX: 3f, leftY: float.NaN, leftTrigger: -1f);

        Assert.Equal((1f, 0f, 0f), (state.LeftX, state.LeftY, state.LeftTrigger));
    }
}

public sealed class LastDeviceTests
{
    [Fact]
    public void The_device_used_last_is_carried_across_frames_until_another_is_used()
    {
        var input = new UiInput();
        Assert.Equal(InputDevice.Pointer, input.LastDevice);

        input.GamepadAction(GamepadButton.A, InputAction.Press);
        Assert.Equal(InputDevice.Gamepad, input.LastDevice);

        var next = new UiInput();
        next.BeginAfter(input);
        Assert.Equal(InputDevice.Gamepad, next.LastDevice);

        next.Key(KeyboardKey.Tab, InputAction.Press, KeyModifiers.None);
        Assert.Equal(InputDevice.Keyboard, next.LastDevice);

        next.MovePointer(new PointF(10f, 10f));
        Assert.Equal(InputDevice.Pointer, next.LastDevice);

        next.Character('a');
        Assert.Equal(InputDevice.Keyboard, next.LastDevice);

        next.Scroll(0, 1);
        Assert.Equal(InputDevice.Pointer, next.LastDevice);

        next.ScrollGamepad(new PointF(0f, 0.5f));
        Assert.Equal(InputDevice.Gamepad, next.LastDevice);
    }

    [Fact]
    public void The_pointer_hides_while_the_gamepad_was_used_last_and_comes_back_as_the_mouse_moves()
    {
        var frames = new UiFrames(new DefaultUiState(), body: static _ => { });
        Assert.False(frames.Frame(ui => ui.PointerHidden));

        frames.TapGamepad(GamepadButton.A).Frame();
        Assert.True(frames.Frame(ui => ui.PointerHidden));

        frames.MovePointer(10f, 10f).Frame();
        Assert.False(frames.Frame(ui => ui.PointerHidden));
    }

    [Fact]
    public void An_app_can_keep_the_pointer_shown_with_the_gamepad()
    {
        var frames = new UiFrames(new DefaultUiState(), body: static ui => ui.HidesPointerForGamepad = false);
        frames.TapGamepad(GamepadButton.A).Frame();
        Assert.False(frames.Frame(ui => ui.PointerHidden));
    }

    [Fact]
    public void Letting_go_of_a_key_or_button_and_the_pointer_leaving_change_nothing()
    {
        var input = new UiInput();
        input.GamepadAction(GamepadButton.A, InputAction.Press);

        input.Key(KeyboardKey.LeftShift, InputAction.Release, KeyModifiers.None);
        input.MovePointer(UiInput.Offscreen);
        Assert.Equal(InputDevice.Gamepad, input.LastDevice);

        input.Key(KeyboardKey.Tab, InputAction.Press, KeyModifiers.None);
        input.GamepadAction(GamepadButton.A, InputAction.Release);
        Assert.Equal(InputDevice.Keyboard, input.LastDevice);
    }

    [Fact]
    public void The_left_stick_leaning_past_its_dead_zone_is_the_gamepad()
    {
        var frames = new UiFrames(new DefaultUiState(), body: static _ => { });
        frames.MovePointer(10f, 10f).Frame();
        Assert.Equal(InputDevice.Pointer, frames.Frame(ui => ui.Input.LastDevice));

        frames.MoveGamepadStick(GamepadStick.Left, 0.1f, 0f).Frame();
        Assert.Equal(InputDevice.Pointer, frames.Frame(ui => ui.Input.LastDevice));

        frames.MoveGamepadStick(GamepadStick.Left, 0.3f, 0f).Frame();
        Assert.Equal(InputDevice.Gamepad, frames.Frame(ui => ui.Input.LastDevice));
    }
}

public sealed class GamepadFrameTests
{
    private readonly UiFrames _frames;
    private readonly List<GamepadStroke> _strokes = new();
    private int _activations;
    private int _cancels;
    private bool _tookActivate;

    public GamepadFrameTests() => _frames = new UiFrames(new DefaultUiState(), body: Body) { FrameTime = 1f / 60f };

    private void Body(Ui ui)
    {
        if (_tookActivate && ui.Input.TakeActivate()) _activations++;
        if (ui.Input.TakeCancel()) _cancels++;
        _strokes.AddRange(ui.Input.Gamepad.AsSpan());
    }

    [Fact]
    public void A_held_d_pad_repeats_in_the_frames_once_the_delay_passes()
    {
        _frames.PressGamepad(GamepadButton.DpadRight).Frame();
        Assert.Equal([new GamepadStroke(GamepadButton.DpadRight, false)], _strokes);

        _frames.Frame(20);
        Assert.Single(_strokes);

        _frames.Frame(6);
        Assert.Equal(new GamepadStroke(GamepadButton.DpadRight, true), _strokes[^1]);
        var repeats = _strokes.Count - 1;

        _frames.Frame(5);
        Assert.Equal(repeats + 1, _strokes.Count - 1);

        _frames.ReleaseGamepad(GamepadButton.DpadRight).Frame(30);
        Assert.Equal(repeats + 1, _strokes.Count - 1);
    }

    [Fact]
    public void Enter_space_and_a_activate_and_are_taken()
    {
        _tookActivate = true;
        _frames.Key(KeyboardKey.Enter).Frame();
        _frames.Key(KeyboardKey.Space).Frame();
        _frames.TapGamepad(GamepadButton.A).Frame();
        _frames.TapGamepad(GamepadButton.X).Frame();

        Assert.Equal(3, _activations);
        Assert.Equal([new GamepadStroke(GamepadButton.X, false)], _strokes);
    }

    [Fact]
    public void Escape_and_b_cancel()
    {
        _frames.Key(KeyboardKey.Escape).Frame();
        _frames.TapGamepad(GamepadButton.B).Frame();
        _frames.TapGamepad(GamepadButton.A).Frame();

        Assert.Equal(2, _cancels);
    }

    [Fact]
    public void Going_behind_lets_go_of_the_pad_and_a_button_still_held_does_not_press_again()
    {
        _frames.PressGamepad(GamepadButton.A).Frame();
        Assert.True(_frames.Frame(ui => ui.Input.IsGamepadDown(GamepadButton.A)));

        _frames.Background().Frame();
        Assert.False(_frames.Frame(ui => ui.Input.IsGamepadDown(GamepadButton.A)));

        _frames.Foreground().Frame(2);
        Assert.Single(_strokes);
        Assert.False(_frames.Frame(ui => ui.Input.IsGamepadDown(GamepadButton.A)));
    }

    [Fact]
    public void A_stroke_does_not_reach_what_is_under_a_layer()
    {
        var under = 0;
        var frames = new UiFrames(new DefaultUiState(), body: ui =>
        {
            under += ui.Input.Gamepad.Count;
            using (ui.Layer(ui.GetId("top"))) { }
        });

        frames.Frame().TapGamepad(GamepadButton.A).Frame();

        Assert.Equal(0, under);
    }
}

public sealed class GamepadWidgetTests
{
    private readonly UiFrames _frames;
    private readonly List<string> _picks = new();
    private bool _open;
    private int _okClicks;
    private bool _focusVisible;
    private PointF? _menuAt;

    public GamepadWidgetTests() => _frames = new UiFrames(new DefaultUiState(), width: 800f, height: 600f, body: Body) { FrameTime = 1f / 60f };

    private void Body(Ui ui)
    {
        if (ui.Button("OK")) _okClicks++;

        var targetId = ui.GetId("target");
        var target = ui.Interact(targetId);
        if (target.Pressed) ui.Focus(targetId, takesText: false);
        ui.TabStop(targetId);
        var at = ui.ContextMenuAsked(targetId);
        if (at != null)
        {
            _menuAt = at;
            ui.OpenContextMenu("ctx", at);
        }
        ui.Leaf(targetId, new Box { Width = 200f, Height = 100f });
        if (ui.Input.TakeGamepad(GamepadButton.Y)) ui.Focus(targetId, takesText: false);
        _focusVisible = ui.FocusVisible;

        using (var menu = ui.ContextMenu("ctx"))
        {
            if (menu.IsOpen && ui.MenuItem("Copy")) _picks.Add("Copy");
            if (menu.IsOpen && ui.MenuItem("Paste")) _picks.Add("Paste");
        }

        using var dialog = ui.Dialog("dialog", "Settings", ref _open);
        if (dialog.IsOpen) ui.Text("Inside");
    }

    [Fact]
    public void A_activates_the_focused_button()
    {
        _frames.Frame().Key(KeyboardKey.Tab).Frame(2);

        _frames.TapGamepad(GamepadButton.A).Frame();

        Assert.Equal(1, _okClicks);
    }

    [Fact]
    public void A_does_not_activate_a_button_without_focus()
    {
        _frames.Frame().TapGamepad(GamepadButton.A).Frame(2);

        Assert.Equal(0, _okClicks);
    }

    [Fact]
    public void B_closes_the_dialog()
    {
        _frames.Frame();
        _open = true;
        _frames.Frame(2);
        Assert.True(_frames.Drew("Inside"));

        _frames.TapGamepad(GamepadButton.B).Frame(2);

        Assert.False(_open);
    }

    [Fact]
    public void Menu_opens_the_focused_element_s_context_menu_under_its_start()
    {
        _frames.Frame();
        var target = _frames.RectOf("target");
        _frames.TapGamepad(GamepadButton.Y).Frame(2);

        _frames.TapGamepad(GamepadButton.Menu).Frame(2);

        Assert.Equal(new PointF(target.X, target.Bottom), _menuAt);
        Assert.True(_frames.Drew("Copy"));
    }

    [Fact]
    public void Menu_asks_nothing_of_an_element_without_focus()
    {
        _frames.Frame().TapGamepad(GamepadButton.Menu).Frame(2);

        Assert.Null(_menuAt);
        Assert.False(_frames.Drew("Copy"));
    }

    [Fact]
    public void The_menu_key_and_shift_f10_ask_for_it_too_but_f10_alone_does_not()
    {
        _frames.Frame().TapGamepad(GamepadButton.Y).Frame(2);

        _frames.Key(KeyboardKey.F10).Frame(2);
        Assert.Null(_menuAt);
        _frames.Key(KeyboardKey.F10, KeyModifiers.Shift).Frame(2);
        Assert.NotNull(_menuAt);
        Assert.True(_frames.Drew("Copy"));
    }

    [Fact]
    public void A_right_click_asks_for_it_at_the_pointer()
    {
        _frames.Frame();
        var target = _frames.RectOf("target");
        _frames.Click(target.X + 10f, target.Y + 20f, PointerButton.Right).Frame();

        Assert.Equal(new PointF(target.X + 10f, target.Y + 20f), _menuAt);
    }

    [Fact]
    public void The_d_pad_moves_through_the_menu_a_picks_and_b_closes()
    {
        _frames.Frame().TapGamepad(GamepadButton.Y).Frame(2);
        _frames.TapGamepad(GamepadButton.Menu).Frame(2);

        _frames.TapGamepad(GamepadButton.DpadDown).Frame(2);
        _frames.TapGamepad(GamepadButton.DpadDown).Frame(2);
        _frames.TapGamepad(GamepadButton.A).Frame(2);
        Assert.Equal(["Paste"], _picks);
        Assert.False(_frames.Drew("Paste"));

        _frames.TapGamepad(GamepadButton.Menu).Frame(2);
        Assert.True(_frames.Drew("Paste"));
        _frames.TapGamepad(GamepadButton.B).Frame(2);
        Assert.False(_frames.Drew("Paste"));
        Assert.Equal(["Paste"], _picks);
    }

    [Fact]
    public void Focus_moved_on_a_gamepad_stroke_is_shown_and_on_a_press_is_not()
    {
        _frames.Frame().TapGamepad(GamepadButton.Y).Frame(2);
        Assert.True(_focusVisible);

        _frames.Frame().ClickOn("target").Frame();
        Assert.False(_focusVisible);
    }
}
