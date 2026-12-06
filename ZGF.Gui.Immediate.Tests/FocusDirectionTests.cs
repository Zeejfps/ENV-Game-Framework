using ZGF.Desktop;
using ZGF.Gui.Immediate.Widgets;

namespace ZGF.Gui.Immediate.Tests;

/// <summary>A stop drawn at a place of its own, for laying out what the d-pad moves through.</summary>
internal readonly record struct PlacedStop(string Name, float X, float Y, float Width = 40f, float Height = 40f);

public sealed class FocusDirectionTests
{
    private readonly List<PlacedStop> _stops = new();
    private readonly UiFrames _frames;
    private Ui? _ui;
    private string? _focused;
    private Action<Ui>? _extra;

    public FocusDirectionTests() => _frames = new UiFrames(new DefaultUiState(), width: 800f, height: 600f, body: Body) { FrameTime = 1f / 60f };

    private void Body(Ui ui)
    {
        _ui = ui;
        _focused = null;
        foreach (var stop in _stops)
            Place(ui, stop);
        _extra?.Invoke(ui);
    }

    private void Place(Ui ui, PlacedStop stop)
    {
        var id = ui.GetId(stop.Name);
        if (ui.TabStop(id))
            _focused = stop.Name;
        using (ui.Float(0f, 0f, stop.X, stop.Y, new Box { Width = stop.Width, Height = stop.Height }, id: id)) { }
    }

    /// <summary>Focuses <paramref name="name"/> with a d-pad press from nothing focused, which lands on the first
    /// stop, so <paramref name="name"/> must be listed first.</summary>
    private void EnterAt(string name)
    {
        _frames.Frame().TapGamepad(GamepadButton.DpadDown).Frame(2);
        Assert.Equal(name, _focused);
    }

    private string? Press(GamepadButton button)
    {
        _frames.TapGamepad(button).Frame(2);
        return _focused;
    }

    [Fact]
    public void The_focused_stop_tells_where_it_was_laid_out_and_nothing_focused_tells_nothing()
    {
        _stops.AddRange([new("first", 10f, 20f), new("second", 300f, 200f, 60f, 30f)]);
        _frames.Frame();
        Assert.False(_frames.Frame(ui => ui.TryGetFocusRect(out _)));

        EnterAt("first");
        Press(GamepadButton.DpadRight);

        var rect = _frames.Frame(ui => ui.TryGetFocusRect(out var at) ? at : default);
        Assert.Equal(new UiRect(300f, 200f, 60f, 30f), rect);
    }

    [Fact]
    public void A_stop_in_the_beam_wins_over_a_nearer_one_out_of_it()
    {
        _stops.AddRange([new("from", 0f, 100f), new("near", 60f, 160f), new("beam", 300f, 100f)]);
        EnterAt("from");

        Assert.Equal("beam", Press(GamepadButton.DpadRight));
    }

    [Fact]
    public void Among_stops_in_the_beam_the_nearest_wins_and_on_a_tie_the_one_more_in_line()
    {
        _stops.AddRange([new("from", 0f, 100f), new("off", 100f, 125f), new("far", 200f, 100f), new("line", 100f, 100f)]);
        EnterAt("from");

        Assert.Equal("line", Press(GamepadButton.DpadRight));
        Assert.Equal("far", Press(GamepadButton.DpadRight));
    }

    [Fact]
    public void Out_of_the_beam_the_offset_across_counts_twice_the_gap_along()
    {
        // across: gap 60 + 2 × 100 = 260; along: gap 260 + 2 × 50 = 360.
        _stops.AddRange([new("from", 0f, 100f), new("along", 300f, 150f), new("across", 100f, 200f)]);
        EnterAt("from");

        Assert.Equal("across", Press(GamepadButton.DpadRight));
    }

    [Fact]
    public void Only_stops_past_the_focused_centre_that_way_are_candidates()
    {
        _stops.AddRange([new("from", 100f, 100f), new("behind", 40f, 100f), new("overlapping", 90f, 150f)]);
        EnterAt("from");

        Assert.Equal("from", Press(GamepadButton.DpadRight));
        Assert.Equal("behind", Press(GamepadButton.DpadLeft));
    }

    [Fact]
    public void Nothing_that_way_leaves_focus_and_the_stroke_for_whatever_reads_after()
    {
        _stops.AddRange([new("from", 0f, 100f), new("right", 100f, 100f)]);
        EnterAt("from");

        _frames.TapGamepad(GamepadButton.DpadLeft).Frame();

        Assert.Equal("from", _focused);
        Assert.Equal([new GamepadStroke(GamepadButton.DpadLeft, false)], _ui!.Input.Gamepad.AsSpan().ToArray());

        _frames.TapGamepad(GamepadButton.DpadRight).Frame();
        Assert.Empty(_ui!.Input.Gamepad.AsSpan().ToArray());
    }

    [Fact]
    public void A_stroke_a_widget_takes_does_not_move_focus()
    {
        _stops.AddRange([new("from", 0f, 100f), new("right", 100f, 100f)]);
        EnterAt("from");
        _extra = ui => ui.Input.TakeGamepad(GamepadButton.DpadRight);

        Assert.Equal("from", Press(GamepadButton.DpadRight));
    }

    [Fact]
    public void With_nothing_focused_the_d_pad_focuses_the_first_stop_that_shows()
    {
        _stops.AddRange([new("offscreen", -500f, 0f), new("first", 300f, 300f), new("second", 0f, 0f)]);
        _frames.Frame();
        Assert.Null(_focused);

        Assert.Equal("first", Press(GamepadButton.DpadRight));
        Assert.True(_frames.Frame(ui => ui.FocusVisible));
    }

    [Fact]
    public void With_nothing_focused_a_focuses_the_first_stop_without_activating_it()
    {
        var clicks = 0;
        _extra = ui =>
        {
            using (ui.Column())
            {
                if (ui.Button("OK")) clicks++;
                ui.Button("Cancel");
            }
        };
        _frames.Frame();

        _frames.TapGamepad(GamepadButton.A).Frame(2);
        Assert.Equal(0, clicks);
        Assert.True(_frames.Frame(ui => ui.FocusVisible));

        _frames.TapGamepad(GamepadButton.A).Frame(2);
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void A_with_no_stops_to_focus_is_left_to_the_app()
    {
        var activations = 0;
        _extra = ui =>
        {
            if (ui.Input.TakeActivate()) activations++;
        };
        _frames.Frame().TapGamepad(GamepadButton.A).Frame();

        Assert.Equal(1, activations);
    }

    [Fact]
    public void Entering_a_focus_group_by_direction_lands_where_it_was_left()
    {
        _extra = ui =>
        {
            for (var row = 0; row < 2; row++)
            {
                using (ui.FocusGroup($"row{row}"))
                {
                    for (var column = 0; column < 3; column++)
                        Place(ui, new PlacedStop($"{row}:{column}", column * 100f, row * 100f));
                }
            }
        };
        EnterAt("0:0");

        Assert.Equal("0:1", Press(GamepadButton.DpadRight));
        Assert.Equal("0:2", Press(GamepadButton.DpadRight));
        Assert.Equal("1:2", Press(GamepadButton.DpadDown));
        Assert.Equal("1:1", Press(GamepadButton.DpadLeft));
        Assert.Equal("1:0", Press(GamepadButton.DpadLeft));

        Assert.Equal("0:2", Press(GamepadButton.DpadUp));
        Assert.Equal("1:0", Press(GamepadButton.DpadDown));
    }

    [Fact]
    public void A_group_s_remembered_stop_no_longer_recorded_gives_way_to_the_nearest()
    {
        var wide = true;
        _extra = ui =>
        {
            using (ui.FocusGroup("top"))
            {
                Place(ui, new PlacedStop("top:0", 0f, 0f));
                if (wide) Place(ui, new PlacedStop("top:1", 300f, 0f));
            }
            Place(ui, new PlacedStop("below", 0f, 100f));
        };
        EnterAt("top:0");
        Assert.Equal("top:1", Press(GamepadButton.DpadRight));
        Assert.Equal("below", Press(GamepadButton.DpadDown));

        wide = false;
        Assert.Equal("top:0", Press(GamepadButton.DpadUp));
    }

    [Fact]
    public void Focus_into_a_group_lands_on_the_stop_it_remembers_from_a_group_inside_it()
    {
        _extra = ui =>
        {
            using (ui.FocusGroup("side"))
                Place(ui, new PlacedStop("side:0", 0f, 0f));
            using (ui.FocusGroup("page"))
            {
                for (var row = 0; row < 2; row++)
                {
                    using (ui.FocusGroup($"row{row}"))
                    {
                        for (var column = 0; column < 2; column++)
                            Place(ui, new PlacedStop($"{row}:{column}", 100f + column * 100f, row * 100f));
                    }
                }
            }
        };
        EnterAt("side:0");
        Assert.Equal("0:0", Press(GamepadButton.DpadRight));
        Assert.Equal("1:0", Press(GamepadButton.DpadDown));
        Assert.Equal("1:1", Press(GamepadButton.DpadRight));

        _frames.Frame(ui => ui.FocusInto("side"));
        _frames.Frame(2);
        Assert.Equal("side:0", _focused);

        _frames.Frame(ui => ui.FocusInto("page"));
        _frames.Frame(2);
        Assert.Equal("1:1", _focused);
    }

    [Theory]
    [InlineData(true, "tab:1")]
    [InlineData(false, "tab:0")]
    public void A_group_in_a_state_scope_hidden_past_its_memory_s_lifetime_remembers_only_while_kept(bool kept, string landing)
    {
        var shown = true;
        var group = 0;
        var second = 0;
        _stops.AddRange([new("outside", 0f, 0f)]);
        _extra = ui =>
        {
            if (!shown)
            {
                if (kept) ui.KeepState("tab-state");
                return;
            }

            group = ui.GetId("tab");
            using (ui.UniqueId(ui.GetId("tab-state")))
                second = ui.GetId("tab:1");
            using (ui.StateScope("tab-state"))
            using (ui.FocusGroup(group))
            {
                Place(ui, new PlacedStop("tab:0", 100f, 100f));
                Place(ui, new PlacedStop("tab:1", 200f, 100f));
            }
        };
        EnterAt("outside");
        _frames.Frame(ui => ui.FocusOnto(second));
        _frames.Frame(2);
        Assert.Equal("tab:1", _focused);
        _frames.Frame(ui => ui.FocusOnto(ui.GetId("outside")));
        _frames.Frame(2);
        Assert.Equal("outside", _focused);

        shown = false;
        _frames.Frame(1500);
        shown = true;
        _frames.Frame();
        _frames.Frame(ui => ui.FocusInto(group));
        _frames.Frame(2);

        Assert.Equal(landing, _focused);
    }

    [Fact]
    public void Focus_into_a_group_not_remembering_lands_on_its_first_stop_shown_whole()
    {
        _stops.AddRange([new("outside", 0f, 0f)]);
        _extra = ui =>
        {
            using (ui.FocusGroup("page"))
            {
                Place(ui, new PlacedStop("cut", 100f, -20f));
                Place(ui, new PlacedStop("whole", 200f, 100f));
            }
        };
        EnterAt("outside");
        _frames.Frame(ui => ui.FocusInto("page"));
        _frames.Frame(2);
        Assert.Equal("whole", _focused);

        _frames.Frame(ui => ui.FocusInto("outside-group"));
        _frames.Frame(2);
        Assert.Equal("whole", _focused);

        _frames.Frame(ui => ui.FocusInto("page", remembered: false));
        _frames.Frame(2);
        Assert.Equal("whole", _focused);
    }

    [Fact]
    public void In_top_layer_is_false_under_a_modal()
    {
        bool? under = null;
        bool? inside = null;
        _frames.Frame(ui =>
        {
            under = ui.InTopLayer;
            using (ui.Modal(ui.GetId("modal")))
                inside = ui.InTopLayer;
        });
        _frames.Frame(ui =>
        {
            under = ui.InTopLayer;
            using (ui.Modal(ui.GetId("modal")))
                inside = ui.InTopLayer;
        });

        Assert.False(under);
        Assert.True(inside);
    }

    [Fact]
    public void Moving_only_reaches_the_stops_of_the_topmost_layer()
    {
        var modal = false;
        _stops.AddRange([new("page", 0f, 0f), new("page right", 100f, 200f)]);
        _extra = ui =>
        {
            if (!modal) return;
            using (ui.Modal(ui.GetId("modal")))
            {
                Place(ui, new PlacedStop("in", 0f, 200f));
                Place(ui, new PlacedStop("in far", 400f, 260f));
            }
        };
        EnterAt("page");

        modal = true;
        _frames.Frame(2);
        Assert.Null(_focused);
        Assert.Equal("in", Press(GamepadButton.DpadDown));
        // The page's stop above and the one in line to the right are not reached.
        Assert.Equal("in", Press(GamepadButton.DpadUp));
        Assert.Equal("in far", Press(GamepadButton.DpadRight));
    }

    [Fact]
    public void Move_focus_by_direction_moves_as_the_d_pad_does()
    {
        _stops.AddRange([new("from", 0f, 100f), new("below", 0f, 300f), new("right", 300f, 100f)]);
        EnterAt("from");

        _frames.Frame(ui => ui.MoveFocus(FocusDirection.Down));
        _frames.Frame(2);
        Assert.Equal("below", _focused);

        _frames.Frame(ui => ui.MoveFocus(FocusDirection.Down));
        _frames.Frame(2);
        Assert.Equal("below", _focused);
    }

    [Fact]
    public void A_stop_clipped_away_by_what_does_not_scroll_is_not_reached()
    {
        _extra = ui =>
        {
            Place(ui, new PlacedStop("from", 0f, 100f));
            using (ui.Float(0f, 0f, 100f, 100f, new Box { Width = 50f, Height = 50f, Clip = true, Direction = Direction.Horizontal }))
            {
                ui.Leaf(new Box { Width = 100f, Height = 40f });
                var hidden = ui.GetId("hidden");
                if (ui.TabStop(hidden)) _focused = "hidden";
                ui.Leaf(hidden, new Box { Width = 40f, Height = 40f });
            }
            Place(ui, new PlacedStop("shown", 500f, 100f));
        };
        EnterAt("from");

        Assert.Equal("shown", Press(GamepadButton.DpadRight));
    }
}

public sealed class FocusScrollTests
{
    private const int Count = 10;
    private const float RowHeight = 50f;
    private readonly UiFrames _frames;
    private int _focused = -1;
    private bool _placesItself;
    private int _scrollId;

    public FocusScrollTests() => _frames = new UiFrames(new DefaultUiState(), width: 400f, height: 600f, body: Body) { FrameTime = 1f / 60f };

    private void Body(Ui ui)
    {
        _focused = -1;
        _scrollId = ui.GetId("scroll");
        if (_placesItself)
            ui.ScrollsToFocusItself(_scrollId);
        using (ui.Scroll(_scrollId, new Box { Height = 200f, Gap = 0f }))
        {
            for (var i = 0; i < Count; i++)
            {
                var id = ui.GetId(i);
                if (ui.TabStop(id))
                    _focused = i;
                ui.Leaf(id, new Box { Width = 100f, Height = RowHeight });
            }
        }
    }

    private float Offset => _frames.Frame(ui => ui.ScrollOffset(_scrollId).Y);

    private void Down(int times)
    {
        for (var i = 0; i < times; i++)
            _frames.TapGamepad(GamepadButton.DpadDown).Frame(2);
    }

    [Fact]
    public void Moving_focus_scrolls_it_into_view_with_room_round_it()
    {
        _frames.Frame();
        Down(6);
        Assert.Equal(5, _focused);

        // Row 5 ends at 300; shown whole with 20 under it in a view 200 tall.
        Assert.Equal(120f, Offset);

        _frames.TapGamepad(GamepadButton.DpadUp).Frame(2);
        _frames.TapGamepad(GamepadButton.DpadUp).Frame(2);
        _frames.TapGamepad(GamepadButton.DpadUp).Frame(2);
        Assert.Equal(2, _focused);
        // Row 2 starts at 100; shown with 20 over it.
        Assert.Equal(80f, Offset);
    }

    [Fact]
    public void Tab_scrolls_focus_into_view_too()
    {
        _frames.Frame();
        for (var i = 0; i < 6; i++)
            _frames.Key(ZGF.KeyboardModule.KeyboardKey.Tab).Frame(2);

        Assert.Equal(5, _focused);
        Assert.Equal(120f, Offset);
    }

    [Fact]
    public void A_scroll_that_places_focus_itself_is_left_alone()
    {
        _placesItself = true;
        _frames.Frame();
        Down(6);

        Assert.Equal(5, _focused);
        Assert.Equal(0f, Offset);
    }
}

public sealed class GamepadScrollTests
{
    private readonly UiFrames _frames;
    private int _page;
    private int _shelf;
    private bool _focusShelf;
    private bool _onlyAroundFocus;

    public GamepadScrollTests() => _frames = new UiFrames(new DefaultUiState(), width: 400f, height: 300f, body: Body) { FrameTime = 1f / 60f };

    private void Body(Ui ui)
    {
        _page = ui.GetId("page");
        _shelf = ui.GetId("shelf");
        if (_onlyAroundFocus)
            ui.StickScrollsOnlyAroundFocus();
        using (ui.Scroll(_page, new Box { Gap = 0f }))
        {
            using (ui.Scroll(_shelf, new Box { Direction = Direction.Horizontal, Gap = 0f }))
            {
                for (var i = 0; i < 10; i++)
                {
                    var id = ui.GetId($"card{i}");
                    ui.TabStop(id);
                    if (_focusShelf && i == 0) ui.Focus(id, takesText: false);
                    ui.Leaf(id, new Box { Width = 100f, Height = 100f });
                }
            }
            ui.Leaf(new Box { Width = 100f, Height = 2000f });
        }
        _focusShelf = false;
    }

    private (float X, float Y) Offsets(int id) => _frames.Frame(ui => ui.ScrollOffset(id));

    [Fact]
    public void With_nothing_focused_the_stick_scrolls_the_outermost_scroll()
    {
        _frames.Frame(2);
        _frames.MoveGamepadStick(GamepadStick.Right, 0f, 1f).Frame(10).MoveGamepadStick(GamepadStick.Right, 0f, 0f);

        // 1500 points a second at full lean, over 10 frames of a sixtieth.
        Assert.InRange(Offsets(_page).Y, 249f, 251f);
        Assert.Equal(0f, Offsets(_shelf).X);
    }

    [Fact]
    public void The_stick_leaning_in_a_frame_given_no_time_asks_to_animate_so_the_next_scrolls()
    {
        _frames.Frame(2);
        // The host gives a frame no time while nothing animates, as the first one the stick leans in from rest.
        var step = _frames.FrameTime;
        _frames.FrameTime = 0f;
        _frames.MoveGamepadStick(GamepadStick.Right, 0f, 1f).Frame();
        _frames.FrameTime = step;

        Assert.True(_frames.Animating.HasFlag(FramePending.Animation));
        _frames.MoveGamepadStick(GamepadStick.Right, 0f, 0f);
        Assert.Equal(0f, Offsets(_page).Y);
    }

    [Fact]
    public void The_stick_at_rest_asks_for_no_frame()
    {
        _frames.Frame(2);

        Assert.False(_frames.Animating.HasFlag(FramePending.Animation));
    }

    [Fact]
    public void Asked_to_scroll_only_around_focus_the_stick_leaves_the_outermost_scroll_while_focus_has_none()
    {
        _onlyAroundFocus = true;
        _frames.Frame(2);
        _frames.MoveGamepadStick(GamepadStick.Right, 0f, 1f).Frame(10).MoveGamepadStick(GamepadStick.Right, 0f, 0f);

        Assert.Equal(0f, Offsets(_page).Y);

        // Around focus it still scrolls.
        _focusShelf = true;
        _frames.Frame(2);
        _frames.MoveGamepadStick(GamepadStick.Right, 0f, 1f).Frame(4).MoveGamepadStick(GamepadStick.Right, 0f, 0f);
        Assert.InRange(Offsets(_page).Y, 99f, 101f);
    }

    [Fact]
    public void The_stick_scrolls_the_innermost_scroll_around_focus_that_moves_that_way()
    {
        _frames.Frame(2);
        _focusShelf = true;
        _frames.Frame(2);

        _frames.MoveGamepadStick(GamepadStick.Right, 1f, 0f).Frame(4).MoveGamepadStick(GamepadStick.Right, 0f, 0f);
        Assert.InRange(Offsets(_shelf).X, 99f, 101f);
        Assert.Equal(0f, Offsets(_page).Y);

        _frames.MoveGamepadStick(GamepadStick.Right, 0f, 1f).Frame(4).MoveGamepadStick(GamepadStick.Right, 0f, 0f);
        Assert.InRange(Offsets(_page).Y, 99f, 101f);
    }

    [Fact]
    public void The_stick_scrolls_by_its_lean_squared()
    {
        _frames.Frame(2);
        // 0.6 of the travel, less the dead zone of 0.2, is half the rest: a quarter of full speed.
        _frames.MoveGamepadStick(GamepadStick.Right, 0f, 0.6f).Frame(4).MoveGamepadStick(GamepadStick.Right, 0f, 0f);

        Assert.InRange(Offsets(_page).Y, 24f, 26f);
    }
}

public sealed class GamepadYieldTests
{
    private readonly UiFrames _frames;
    private readonly List<GamepadStroke> _seen = new();
    private bool _yield;
    private int _reclaims;
    private bool _heldSeen;
    private GivenGamepad _given;

    public GamepadYieldTests() => _frames = new UiFrames(new DefaultUiState(), body: Body) { FrameTime = 1f / 60f };

    private void Body(Ui ui)
    {
        _seen.AddRange(ui.Input.Gamepad.AsSpan());
        _heldSeen = ui.Input.IsGamepadDown(GamepadButton.View);
        if (ui.GamepadReclaimed) _reclaims++;
        _given = _yield ? ui.YieldGamepad() : GivenGamepad.None;
    }

    [Fact]
    public void What_the_pad_is_given_to_reads_it_whole_from_the_frame_after_the_first_yield()
    {
        _yield = true;
        _frames.PressGamepad(GamepadButton.A).Frame();
        Assert.False(_given.IsGiven);

        _frames.MoveGamepadStick(GamepadStick.Left, 0.9f, 0.1f).MoveGamepadStick(GamepadStick.Right, 0f, 0.6f)
            .PullGamepadTriggers(0.1f, 0.8f).Frame();

        Assert.True(_given.IsGiven);
        Assert.Equal(0.9f, _given.State.LeftX);
        Assert.Equal(0.8f, _given.State.RightTrigger);
        Assert.True(_given.State.IsDown(GamepadButton.A));
        Assert.Equal(GamepadButtons.Of(GamepadButton.A, GamepadButton.DpadRight, GamepadButton.RightTrigger), _given.Held);
        // 0.6 less the dead zone of 0.2 is half of what is left.
        Assert.Equal(0f, _given.RightStick.X);
        Assert.InRange(_given.RightStick.Y, 0.49f, 0.51f);
        // The UI saw only A, pressed on the frame that first asked, before the pad was given away.
        Assert.Equal([new GamepadStroke(GamepadButton.A, false)], _seen);
    }

    [Fact]
    public void The_stick_lets_go_of_its_direction_a_little_below_where_it_pressed_it()
    {
        _yield = true;
        _frames.Frame();
        _frames.MoveGamepadStick(GamepadStick.Left, 0f, -0.8f).Frame();
        Assert.True(_given.Held.Contains(GamepadButton.DpadUp));

        // 0.55 is past the line letting go (0.35 of what is left after the dead zone) but short of the one pressing (0.5).
        _frames.MoveGamepadStick(GamepadStick.Left, 0f, -0.55f).Frame();
        Assert.True(_given.Held.Contains(GamepadButton.DpadUp));
        _frames.MoveGamepadStick(GamepadStick.Left, 0f, -0.3f).Frame();
        Assert.False(_given.Held.Contains(GamepadButton.DpadUp));
    }

    [Fact]
    public void Nothing_is_given_on_the_frame_view_takes_the_pad_back()
    {
        _yield = true;
        _frames.Frame();
        _frames.PressGamepad(GamepadButton.View).Frame();
        Assert.True(_given.IsGiven);
        Assert.True(_given.State.IsDown(GamepadButton.View));

        _frames.Frame(50);
        Assert.Equal(1, _reclaims);
        Assert.False(_given.IsGiven);
    }

    [Fact]
    public void Whether_a_pad_is_connected_is_known_while_it_is_given_away()
    {
        _yield = true;
        _frames.Frame();
        Assert.False(_frames.Frame(ui => ui.Input.GamepadConnected));

        _frames.PressGamepad(GamepadButton.B).Frame();
        Assert.True(_frames.Frame(ui => ui.Input.GamepadConnected));

        _frames.DisconnectGamepad().Frame();
        Assert.False(_frames.Frame(ui => ui.Input.GamepadConnected));
        Assert.False(_given.IsGiven);
    }

    [Fact]
    public void A_pad_reads_at_rest_but_connected_once_the_app_goes_behind()
    {
        _yield = true;
        _frames.Frame();
        _frames.PressGamepad(GamepadButton.B).MoveGamepadStick(GamepadStick.Left, 1f, 0f).Frame();
        Assert.True(_given.State.IsDown(GamepadButton.B));

        _frames.Background().Frame();
        Assert.True(_given.IsGiven);
        Assert.Equal(GamepadState.Connected(), _given.State);
        Assert.True(_given.Held.IsEmpty);
    }

    [Fact]
    public void A_yielded_pad_reaches_the_ui_again_the_frame_after_the_yield_stops()
    {
        _yield = true;
        _frames.Frame();
        _frames.TapGamepad(GamepadButton.A).Frame();
        _frames.MoveGamepadStick(GamepadStick.Right, 0f, 1f).Frame();
        Assert.Empty(_seen);
        Assert.True(_frames.Frame(ui => ui.Input.GamepadScroll == default));
        Assert.Equal(InputDevice.Gamepad, _frames.Frame(ui => ui.Input.LastDevice));

        _yield = false;
        _frames.Frame();
        _frames.TapGamepad(GamepadButton.X).Frame();
        Assert.Equal([new GamepadStroke(GamepadButton.X, false)], _seen);
        Assert.False(_frames.Frame(ui => ui.Input.GamepadScroll == default));
    }

    [Fact]
    public void Holding_view_three_quarters_of_a_second_takes_the_pad_back_for_one_frame()
    {
        _yield = true;
        _frames.Frame();
        _frames.PressGamepad(GamepadButton.View).Frame();
        Assert.False(_heldSeen);
        Assert.True(_frames.WakeAt < double.PositiveInfinity);

        _frames.Frame(40);
        Assert.Equal(0, _reclaims);

        _frames.Frame(10);
        Assert.Equal(1, _reclaims);
        Assert.True(_heldSeen);

        // Still asked to yield, but View is still held: the pad stays with the UI.
        _frames.Frame(60);
        Assert.Equal(1, _reclaims);
        _frames.TapGamepad(GamepadButton.X).Frame();
        Assert.Equal([new GamepadStroke(GamepadButton.X, false)], _seen);

        // Let go of, the next call yields again.
        _frames.ReleaseGamepad(GamepadButton.View).Frame(2);
        _frames.TapGamepad(GamepadButton.Y).Frame();
        Assert.Equal([new GamepadStroke(GamepadButton.X, false)], _seen);
    }

    [Fact]
    public void View_let_go_of_before_the_time_starts_the_hold_over()
    {
        _yield = true;
        _frames.Frame();
        _frames.PressGamepad(GamepadButton.View).Frame(30);
        _frames.ReleaseGamepad(GamepadButton.View).Frame();
        _frames.PressGamepad(GamepadButton.View).Frame(30);

        Assert.Equal(0, _reclaims);
    }
}

public sealed class GamepadListTests
{
    private readonly UiFrames _frames;
    private readonly ListSelection _selection = new();
    private bool _buttonFocused;
    private Ui? _ui;

    public GamepadListTests() => _frames = new UiFrames(new DefaultUiState(), width: 400f, height: 400f, body: Body) { FrameTime = 1f / 60f };

    private void Body(Ui ui)
    {
        _ui = ui;
        using (ui.Column(new Box { Gap = 0f }))
        {
            using (var list = ui.SelectableList(ui.GetId("list"), 3, _selection, box: new Box { Height = 150f }))
            {
                for (var i = list.First; i < list.End; i++)
                {
                    using (list.Row(i, ui.GetId(i)))
                        ui.Text($"row {i}");
                }
            }
            var button = ui.GetId("below");
            _buttonFocused = ui.TabStop(button);
            ui.Leaf(button, new Box { Width = 100f, Height = 30f });
        }
    }

    private void Press(GamepadButton button) => _frames.TapGamepad(button).Frame(2);

    [Fact]
    public void The_list_takes_up_and_down_within_it_and_lets_them_go_at_its_ends()
    {
        _frames.Frame();
        Press(GamepadButton.DpadDown);
        Assert.False(_buttonFocused);
        Assert.Equal(-1, _selection.Index);

        Press(GamepadButton.DpadDown);
        Assert.Equal(0, _selection.Index);
        Press(GamepadButton.DpadDown);
        Press(GamepadButton.DpadDown);
        Assert.Equal(2, _selection.Index);
        Assert.False(_buttonFocused);

        Press(GamepadButton.DpadDown);
        Assert.True(_buttonFocused);
        Assert.Equal(2, _selection.Index);

        Press(GamepadButton.DpadUp);
        Assert.False(_buttonFocused);
        Press(GamepadButton.DpadUp);
        Assert.Equal(1, _selection.Index);
    }

    [Fact]
    public void The_list_leaves_left_and_right_alone()
    {
        _frames.Frame();
        Press(GamepadButton.DpadDown);
        Press(GamepadButton.DpadDown);

        _frames.TapGamepad(GamepadButton.DpadRight).Frame();

        Assert.Equal(0, _selection.Index);
        Assert.Equal([new GamepadStroke(GamepadButton.DpadRight, false)], _ui!.Input.Gamepad.AsSpan().ToArray());
    }
}
