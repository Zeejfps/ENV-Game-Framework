using ZGF.Desktop;
using ZGF.Gui.Immediate.Widgets;

namespace ZGF.Gui.Immediate.Tests;

/// <summary><see cref="Ui.GamepadUsedLastFrame"/>: the pad's strokes something acted on, not those nothing took or
/// those refused.</summary>
public sealed class GamepadUsedTests
{
    private readonly List<PlacedStop> _stops = [new("left", 10f, 10f), new("right", 100f, 10f)];
    private readonly UiFrames _frames;
    private Ui? _ui;
    private Action<Ui>? _extra;

    public GamepadUsedTests()
    {
        _frames = new UiFrames(new DefaultUiState(), width: 400f, height: 300f, body: ui =>
        {
            _ui = ui;
            foreach (var stop in _stops)
            {
                var id = ui.GetId(stop.Name);
                ui.TabStop(id);
                using (ui.Float(0f, 0f, stop.X, stop.Y, new Box { Width = stop.Width, Height = stop.Height }, id: id)) { }
            }
            _extra?.Invoke(ui);
        }) { FrameTime = 1f / 60f };
        _frames.Frame().TapGamepad(GamepadButton.DpadDown).Frame(2);
    }

    /// <summary>What the frame <paramref name="button"/> is pressed in used, read once that frame has ended.</summary>
    private GamepadButtons Press(GamepadButton button)
    {
        _frames.PressGamepad(button).Frame();
        var used = _ui!.GamepadUsedLastFrame;
        _frames.ReleaseGamepad(button).Frame();
        return used;
    }

    private bool Focused(string name) => _frames.Frame(ui => ui.HasFocus(ui.GetId(name)));

    [Fact]
    public void The_d_pad_moving_focus_is_used_and_asks_for_the_next_frame()
    {
        Assert.True(Focused("left"));

        _frames.PressGamepad(GamepadButton.DpadRight).Frame();

        Assert.Equal(GamepadButtons.Of(GamepadButton.DpadRight), _ui!.GamepadUsedLastFrame);
        Assert.True(_frames.UpdateRequested);
        _frames.Frame();
        Assert.True(_ui.GamepadUsedLastFrame.IsEmpty);
        Assert.True(Focused("right"));
    }

    [Fact]
    public void The_d_pad_at_an_edge_is_not_used()
    {
        Assert.True(Press(GamepadButton.DpadLeft).IsEmpty);
        Assert.True(Focused("left"));
    }

    [Fact]
    public void A_route_that_blocks_is_refused_not_used()
    {
        _extra = ui => ui.FocusRoute(ui.GetId("left"), FocusDirection.Right, new FocusTarget.Block());
        _frames.Frame();

        Assert.True(Press(GamepadButton.DpadRight).IsEmpty);
        Assert.True(Focused("left"));
    }

    [Fact]
    public void What_the_app_takes_is_used_and_what_it_refuses_is_not()
    {
        _extra = ui =>
        {
            ui.Input.TakeGamepad(GamepadButton.X);
            ui.Input.RefuseGamepad(GamepadButton.Y);
            ui.Input.TakeCancel();
        };

        Assert.Equal(GamepadButtons.Of(GamepadButton.X), Press(GamepadButton.X));
        Assert.True(Press(GamepadButton.Y).IsEmpty);
        Assert.Equal(GamepadButtons.Of(GamepadButton.B), Press(GamepadButton.B));
        Assert.True(Press(GamepadButton.Menu).IsEmpty);
    }

    [Fact]
    public void A_take_that_acts_is_used_and_one_that_does_not_is_refused()
    {
        var answered = new List<bool>();
        var seen = true;
        var acts = true;
        _extra = ui =>
        {
            if (ui.Input.IsGamepadPressed(GamepadButton.RightBumper))
                answered.Add(ui.Input.TakeGamepad(GamepadButton.RightBumper, acts));
            seen = ui.Input.IsGamepadPressed(GamepadButton.RightBumper);
        };

        Assert.Equal(GamepadButtons.Of(GamepadButton.RightBumper), Press(GamepadButton.RightBumper));
        acts = false;
        Assert.True(Press(GamepadButton.RightBumper).IsEmpty);

        Assert.Equal([true, false], answered);
        Assert.False(seen);
    }

    [Fact]
    public void A_refused_stroke_is_kept_from_what_reads_after()
    {
        var seen = true;
        _extra = ui =>
        {
            ui.Input.RefuseGamepad(GamepadButton.Y);
            seen = ui.Input.IsGamepadPressed(GamepadButton.Y);
        };

        Press(GamepadButton.Y);

        Assert.False(seen);
    }

    [Fact]
    public void Nothing_is_used_while_the_pad_is_given_away()
    {
        _extra = ui =>
        {
            ui.YieldGamepad();
            ui.Input.TakeGamepad(GamepadButton.X);
        };
        _frames.Frame(2);

        Assert.True(Press(GamepadButton.X).IsEmpty);
    }
}
