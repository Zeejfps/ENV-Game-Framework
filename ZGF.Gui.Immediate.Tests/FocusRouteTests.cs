using ZGF.Desktop;

namespace ZGF.Gui.Immediate.Tests;

/// <summary>Routes, exits and ordered groups declared for the d-pad: each wins over what comes after it, and what they
/// cannot reach, or where they do not apply, falls through to the nearest stop that way.</summary>
public sealed class FocusRouteTests
{
    private readonly UiFrames _frames;
    private Ui? _ui;
    private string? _focused;
    private Action<Ui>? _body;

    public FocusRouteTests() => _frames = new UiFrames(new DefaultUiState(), width: 800f, height: 600f, body: Body) { FrameTime = 1f / 60f };

    private void Body(Ui ui)
    {
        _ui = ui;
        _focused = null;
        _body?.Invoke(ui);
    }

    private void Place(Ui ui, string name, float x, float y, float width = 40f, float height = 40f)
    {
        var id = ui.GetId(name);
        if (ui.TabStop(id))
            _focused = name;
        using (ui.Float(0f, 0f, x, y, new Box { Width = width, Height = height }, id: id)) { }
    }

    private static FocusTarget To(Ui ui, string stop) => new FocusTarget.ToStop(ui.GetId(stop));

    /// <summary>Focuses the first stop recorded with a d-pad press from nothing focused, and checks it is
    /// <paramref name="name"/>.</summary>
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

    private GamepadStroke[] StrokesLeft => _ui!.Input.Gamepad.AsSpan().ToArray();

    // Stop routes

    [Fact]
    public void A_route_wins_over_the_nearest_stop_that_way()
    {
        _body = ui =>
        {
            Place(ui, "from", 0f, 100f);
            Place(ui, "near", 100f, 100f);
            Place(ui, "far", 600f, 500f);
            ui.FocusRoute(ui.GetId("from"), FocusDirection.Right, To(ui, "far"));
        };
        EnterAt("from");

        Assert.Equal("far", Press(GamepadButton.DpadRight));
    }

    [Fact]
    public void A_route_only_applies_to_its_own_direction()
    {
        _body = ui =>
        {
            Place(ui, "from", 0f, 100f);
            Place(ui, "near", 100f, 100f);
            Place(ui, "below", 0f, 300f);
            ui.FocusRoute(ui.GetId("from"), FocusDirection.Down, To(ui, "near"));
        };
        EnterAt("from");

        Assert.Equal("near", Press(GamepadButton.DpadRight));
        Assert.Equal("from", Press(GamepadButton.DpadLeft));
        Assert.Equal("near", Press(GamepadButton.DpadDown));
    }

    [Fact]
    public void A_block_keeps_focus_and_takes_the_stroke()
    {
        _body = ui =>
        {
            Place(ui, "from", 0f, 100f);
            Place(ui, "right", 100f, 100f);
            ui.FocusRoute(ui.GetId("from"), FocusDirection.Right, new FocusTarget.Block());
        };
        EnterAt("from");

        _frames.TapGamepad(GamepadButton.DpadRight).Frame();

        Assert.Equal("from", _focused);
        Assert.Empty(StrokesLeft);
    }

    [Fact]
    public void A_route_onto_the_focused_stop_takes_the_stroke_without_moving()
    {
        _body = ui =>
        {
            Place(ui, "from", 0f, 100f);
            Place(ui, "right", 100f, 100f);
            ui.FocusRoute(ui.GetId("from"), FocusDirection.Right, To(ui, "from"));
        };
        EnterAt("from");

        _frames.TapGamepad(GamepadButton.DpadRight).Frame();

        Assert.Equal("from", _focused);
        Assert.Empty(StrokesLeft);
    }

    [Fact]
    public void Nothing_found_leaves_the_stroke_for_whatever_reads_after()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("list", FocusOrder.Vertical))
            {
                Place(ui, "first", 0f, 100f);
                Place(ui, "last", 0f, 200f);
            }
        };
        EnterAt("first");
        Press(GamepadButton.DpadDown);

        _frames.TapGamepad(GamepadButton.DpadDown).Frame();

        Assert.Equal("last", _focused);
        Assert.Equal([new GamepadStroke(GamepadButton.DpadDown, false)], StrokesLeft);
    }

    [Fact]
    public void A_route_to_a_stop_not_recorded_or_out_of_reach_falls_through_to_the_nearest()
    {
        var target = "missing";
        _body = ui =>
        {
            Place(ui, "from", 0f, 100f);
            Place(ui, "near", 100f, 100f);
            // Clipped away by a box that does not scroll.
            using (ui.Float(0f, 0f, 400f, 100f, new Box { Width = 50f, Height = 50f, Clip = true, Direction = Direction.Horizontal }))
            {
                ui.Leaf(new Box { Width = 100f, Height = 40f });
                var hidden = ui.GetId("hidden");
                if (ui.TabStop(hidden)) _focused = "hidden";
                ui.Leaf(hidden, new Box { Width = 40f, Height = 40f });
            }
            ui.FocusRoute(ui.GetId("from"), FocusDirection.Right, To(ui, target));
        };
        EnterAt("from");
        Assert.Equal("near", Press(GamepadButton.DpadRight));

        target = "hidden";
        Press(GamepadButton.DpadLeft);
        Assert.Equal("from", _focused);
        Assert.Equal("near", Press(GamepadButton.DpadRight));
    }

    [Fact]
    public void A_route_into_a_group_lands_where_it_remembers_or_else_on_its_first_stop_shown()
    {
        var remembered = true;
        _body = ui =>
        {
            Place(ui, "from", 0f, 0f);
            using (ui.FocusGroup("row"))
            {
                Place(ui, "row:0", 0f, 300f);
                Place(ui, "row:1", 100f, 300f);
                Place(ui, "row:2", 200f, 300f);
            }
            ui.FocusRoute(ui.GetId("from"), FocusDirection.Down, new FocusTarget.ToGroup(ui.GetId("row"), remembered));
        };
        EnterAt("from");
        Assert.Equal("row:0", Press(GamepadButton.DpadDown));
        Assert.Equal("row:1", Press(GamepadButton.DpadRight));
        Assert.Equal("row:2", Press(GamepadButton.DpadRight));
        Assert.Equal("from", Press(GamepadButton.DpadUp));

        Assert.Equal("row:2", Press(GamepadButton.DpadDown));

        remembered = false;
        Assert.Equal("from", Press(GamepadButton.DpadUp));
        Assert.Equal("row:0", Press(GamepadButton.DpadDown));
    }

    [Fact]
    public void A_route_into_an_empty_group_falls_through_to_the_nearest()
    {
        _body = ui =>
        {
            Place(ui, "from", 0f, 0f);
            Place(ui, "below", 0f, 100f);
            using (ui.FocusGroup("empty")) { }
            ui.FocusRoute(ui.GetId("from"), FocusDirection.Down, new FocusTarget.ToGroup(ui.GetId("empty")));
            ui.FocusExit("empty", FocusDirection.Up, new FocusTarget.Block());
        };
        EnterAt("from");

        Assert.Equal("below", Press(GamepadButton.DpadDown));
    }

    // Ordered groups

    /// <summary>A wide comment, its narrow reply toggle at its left under it, and the next wide comment: the nearest
    /// down from the comment is the next, as it lies in line, so the toggle is reached only in order.</summary>
    private void Comments(Ui ui, FocusOrder order)
    {
        using (ui.FocusGroup("comments", order))
        {
            Place(ui, "comment", 0f, 0f, 600f, 40f);
            Place(ui, "toggle", 0f, 50f, 40f, 20f);
            Place(ui, "next", 0f, 80f, 600f, 40f);
        }
    }

    [Fact]
    public void Without_an_order_down_from_a_wide_stop_passes_the_narrow_one_under_it()
    {
        _body = ui => Comments(ui, FocusOrder.None);
        EnterAt("comment");

        Assert.Equal("next", Press(GamepadButton.DpadDown));
    }

    [Fact]
    public void A_vertical_order_steps_through_its_stops_as_recorded()
    {
        _body = ui => Comments(ui, FocusOrder.Vertical);
        EnterAt("comment");

        Assert.Equal("toggle", Press(GamepadButton.DpadDown));
        Assert.Equal("next", Press(GamepadButton.DpadDown));
        Assert.Equal("toggle", Press(GamepadButton.DpadUp));
        Assert.Equal("comment", Press(GamepadButton.DpadUp));
    }

    [Fact]
    public void A_horizontal_order_steps_left_and_right_and_leaves_across()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("row", FocusOrder.Horizontal))
            {
                Place(ui, "a", 0f, 0f, 300f, 40f);
                Place(ui, "b", 0f, 50f, 40f, 40f);
                Place(ui, "c", 320f, 0f);
            }
            Place(ui, "below", 0f, 200f);
        };
        EnterAt("a");

        Assert.Equal("b", Press(GamepadButton.DpadRight));
        Assert.Equal("c", Press(GamepadButton.DpadRight));
        Assert.Equal("below", Press(GamepadButton.DpadDown));
    }

    [Fact]
    public void An_order_flattens_groups_inside_it_and_passes_over_stops_out_of_reach()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("thread", FocusOrder.Vertical))
            {
                Place(ui, "root", 0f, 0f, 600f, 40f);
                using (ui.Float(0f, 0f, 0f, 50f, new Box { Width = 50f, Height = 20f, Clip = true, Direction = Direction.Horizontal }))
                {
                    ui.Leaf(new Box { Width = 100f, Height = 20f });
                    var hidden = ui.GetId("hidden");
                    if (ui.TabStop(hidden)) _focused = "hidden";
                    ui.Leaf(hidden, new Box { Width = 40f, Height = 20f });
                }
                using (ui.FocusGroup("replies"))
                {
                    Place(ui, "reply", 40f, 80f, 500f, 40f);
                    Place(ui, "more", 40f, 130f, 40f, 20f);
                }
                Place(ui, "field", 0f, 160f, 600f, 40f);
            }
        };
        EnterAt("root");

        Assert.Equal("reply", Press(GamepadButton.DpadDown));
        Assert.Equal("more", Press(GamepadButton.DpadDown));
        Assert.Equal("field", Press(GamepadButton.DpadDown));
        Assert.Equal("more", Press(GamepadButton.DpadUp));
    }

    [Fact]
    public void A_group_recorded_twice_in_order_keeps_its_stops_in_record_order()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("list", FocusOrder.Vertical))
                Place(ui, "a", 0f, 0f);
            Place(ui, "between", 0f, 100f);
            using (ui.FocusGroup("list", FocusOrder.Vertical))
                Place(ui, "c", 0f, 200f);
        };
        EnterAt("a");

        Assert.Equal("c", Press(GamepadButton.DpadDown));
        Assert.Equal("a", Press(GamepadButton.DpadUp));
    }

    [Fact]
    public void Off_the_end_of_an_order_the_nearest_outside_it_wins_over_one_of_its_own()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("list", FocusOrder.Vertical))
            {
                // Recorded first, but lower than the last: down from the last must not go back to it.
                Place(ui, "first", 0f, 200f);
                Place(ui, "last", 0f, 100f);
            }
            Place(ui, "outside", 0f, 400f);
        };
        EnterAt("first");
        Assert.Equal("last", Press(GamepadButton.DpadDown));

        Assert.Equal("outside", Press(GamepadButton.DpadDown));
    }

    [Fact]
    public void Across_an_order_the_nearest_outside_it_wins_over_one_of_its_own()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("list", FocusOrder.Vertical))
            {
                Place(ui, "a", 0f, 0f);
                Place(ui, "b", 100f, 0f);
            }
            Place(ui, "outside", 300f, 100f);
        };
        EnterAt("a");

        Assert.Equal("outside", Press(GamepadButton.DpadRight));
    }

    [Fact]
    public void Off_the_end_of_an_order_its_exit_wins_over_the_nearest()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("list", FocusOrder.Vertical))
            {
                Place(ui, "a", 0f, 0f);
                Place(ui, "b", 0f, 100f);
            }
            Place(ui, "near", 0f, 200f);
            Place(ui, "exit", 500f, 500f);
            ui.FocusExit("list", FocusDirection.Down, To(ui, "exit"));
        };
        EnterAt("a");

        Assert.Equal("b", Press(GamepadButton.DpadDown));
        Assert.Equal("exit", Press(GamepadButton.DpadDown));
    }

    // Group exits

    [Fact]
    public void A_group_with_an_exit_looks_among_its_own_stops_first()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("column"))
            {
                Place(ui, "a", 0f, 0f);
                Place(ui, "b", 200f, 100f);
            }
            Place(ui, "near", 0f, 60f);
            Place(ui, "exit", 500f, 500f);
            ui.FocusExit("column", FocusDirection.Down, To(ui, "exit"));
        };
        EnterAt("a");

        Assert.Equal("b", Press(GamepadButton.DpadDown));
        Assert.Equal("exit", Press(GamepadButton.DpadDown));
    }

    [Fact]
    public void A_block_exit_keeps_focus_in_the_group_and_takes_the_stroke()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("column"))
                Place(ui, "a", 0f, 0f);
            Place(ui, "below", 0f, 100f);
            ui.FocusExit("column", FocusDirection.Down, new FocusTarget.Block());
        };
        EnterAt("a");

        _frames.TapGamepad(GamepadButton.DpadDown).Frame();

        Assert.Equal("a", _focused);
        Assert.Empty(StrokesLeft);
    }

    [Fact]
    public void The_innermost_group_s_exit_wins_over_an_outer_one()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("outer"))
            {
                using (ui.FocusGroup("inner"))
                    Place(ui, "a", 0f, 0f);
            }
            Place(ui, "inner exit", 300f, 300f);
            Place(ui, "outer exit", 500f, 0f);
            ui.FocusExit("inner", FocusDirection.Right, To(ui, "inner exit"));
            ui.FocusExit("outer", FocusDirection.Right, To(ui, "outer exit"));
        };
        EnterAt("a");

        Assert.Equal("inner exit", Press(GamepadButton.DpadRight));
    }

    [Fact]
    public void An_exit_falling_through_goes_to_the_outer_group_which_looks_among_its_own_stops_before_its_exit()
    {
        var outerHasStop = true;
        _body = ui =>
        {
            using (ui.FocusGroup("outer"))
            {
                using (ui.FocusGroup("inner"))
                    Place(ui, "a", 0f, 0f);
                if (outerHasStop)
                    Place(ui, "outer stop", 0f, 300f);
            }
            Place(ui, "near", 0f, 100f);
            Place(ui, "outer exit", 500f, 500f);
            ui.FocusExit("inner", FocusDirection.Down, To(ui, "missing"));
            ui.FocusExit("outer", FocusDirection.Down, To(ui, "outer exit"));
        };
        EnterAt("a");
        Assert.Equal("outer stop", Press(GamepadButton.DpadDown));

        outerHasStop = false;
        _frames.Frame(ui => ui.Focus(ui.GetId("a"), takesText: false));
        _frames.Frame();
        Assert.Equal("a", _focused);
        Assert.Equal("outer exit", Press(GamepadButton.DpadDown));
    }

    [Fact]
    public void An_exit_from_a_group_inside_one_without_exits_is_taken()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("page"))
            {
                using (ui.FocusGroup("section"))
                    Place(ui, "a", 0f, 0f);
                Place(ui, "page stop", 100f, 0f);
            }
            Place(ui, "exit", 500f, 500f);
            ui.FocusExit("section", FocusDirection.Right, To(ui, "exit"));
        };
        EnterAt("a");

        Assert.Equal("exit", Press(GamepadButton.DpadRight));
    }

    // Precedence

    [Fact]
    public void A_route_wins_over_the_order_and_the_order_over_an_exit()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("list", FocusOrder.Vertical))
            {
                Place(ui, "a", 0f, 0f);
                Place(ui, "b", 0f, 100f);
                Place(ui, "c", 0f, 200f);
            }
            Place(ui, "exit", 500f, 500f);
            ui.FocusRoute(ui.GetId("a"), FocusDirection.Down, To(ui, "c"));
            ui.FocusExit("list", FocusDirection.Down, To(ui, "exit"));
            ui.FocusExit("list", FocusDirection.Up, To(ui, "exit"));
        };
        EnterAt("a");

        Assert.Equal("c", Press(GamepadButton.DpadDown));
        Assert.Equal("b", Press(GamepadButton.DpadUp));
        Assert.Equal("a", Press(GamepadButton.DpadUp));
        Assert.Equal("exit", Press(GamepadButton.DpadUp));
    }

    [Fact]
    public void A_route_that_cannot_be_reached_gives_way_to_the_order()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("list", FocusOrder.Vertical))
            {
                Place(ui, "a", 0f, 0f, 600f, 40f);
                Place(ui, "b", 0f, 50f, 40f, 20f);
                Place(ui, "c", 0f, 80f, 600f, 40f);
            }
            ui.FocusRoute(ui.GetId("a"), FocusDirection.Down, To(ui, "missing"));
        };
        EnterAt("a");

        Assert.Equal("b", Press(GamepadButton.DpadDown));
    }

    // Strokes, deferred moves and the keyboard

    [Fact]
    public void A_blocked_stroke_stands_in_for_a_pending_move_as_a_move_does()
    {
        _body = ui =>
        {
            Place(ui, "from", 0f, 0f);
            Place(ui, "below", 0f, 100f);
            Place(ui, "right", 100f, 0f);
            ui.FocusRoute(ui.GetId("from"), FocusDirection.Right, new FocusTarget.Block());
        };
        EnterAt("from");

        _frames.Frame(ui => ui.MoveFocus(FocusDirection.Down));
        _frames.TapGamepad(GamepadButton.DpadRight).Frame(3);
        Assert.Equal("from", _focused);

        // A stroke that finds nothing leaves the pending move to be made.
        _frames.Frame(ui => ui.MoveFocus(FocusDirection.Down));
        _frames.TapGamepad(GamepadButton.DpadLeft).Frame(3);
        Assert.Equal("below", _focused);
    }

    [Fact]
    public void Two_strokes_in_a_frame_each_resolve_from_where_the_one_before_left_focus()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("list", FocusOrder.Vertical))
            {
                Place(ui, "a", 0f, 0f, 600f, 40f);
                Place(ui, "b", 0f, 50f, 40f, 20f);
                Place(ui, "c", 0f, 80f, 600f, 40f);
            }
            Place(ui, "beside b", 100f, 40f);
            ui.FocusRoute(ui.GetId("b"), FocusDirection.Right, To(ui, "c"));
        };
        EnterAt("a");

        _frames.TapGamepad(GamepadButton.DpadDown).TapGamepad(GamepadButton.DpadRight).Frame(2);

        Assert.Equal("c", _focused);
    }

    [Fact]
    public void Move_focus_by_direction_follows_routes_orders_and_blocks()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("list", FocusOrder.Vertical))
            {
                Place(ui, "comment", 0f, 0f, 600f, 40f);
                Place(ui, "toggle", 0f, 50f, 40f, 20f);
                Place(ui, "next", 0f, 80f, 600f, 40f);
            }
            Place(ui, "far", 700f, 500f);
            ui.FocusRoute(ui.GetId("toggle"), FocusDirection.Right, To(ui, "far"));
            ui.FocusRoute(ui.GetId("far"), FocusDirection.Left, new FocusTarget.Block());
        };
        EnterAt("comment");

        _frames.Frame(ui => ui.MoveFocus(FocusDirection.Down));
        _frames.Frame(2);
        Assert.Equal("toggle", _focused);

        _frames.Frame(ui => ui.MoveFocus(FocusDirection.Right));
        _frames.Frame(2);
        Assert.Equal("far", _focused);

        _frames.Frame(ui => ui.MoveFocus(FocusDirection.Left));
        _frames.Frame(2);
        Assert.Equal("far", _focused);
    }

    [Fact]
    public void Move_focus_by_direction_uses_the_declarations_of_the_frame_it_moves_in()
    {
        var routed = false;
        _body = ui =>
        {
            Place(ui, "from", 0f, 0f);
            Place(ui, "near", 100f, 0f);
            Place(ui, "far", 700f, 500f);
            if (routed)
                ui.FocusRoute(ui.GetId("from"), FocusDirection.Right, To(ui, "far"));
        };
        EnterAt("from");

        // Asked for in a frame with no route; made in the next, which declares one.
        _frames.Frame(ui => ui.MoveFocus(FocusDirection.Right));
        routed = true;
        _frames.Frame(2);
        Assert.Equal("far", _focused);
    }

    // Layers

    [Fact]
    public void A_page_s_routes_and_exits_do_not_reach_a_modal_recorded_inside_its_group()
    {
        var modal = false;
        _body = ui =>
        {
            using (ui.FocusGroup("page"))
            {
                Place(ui, "page", 0f, 0f);
                Place(ui, "page below", 0f, 100f);
                if (modal)
                {
                    using (ui.Modal(ui.GetId("modal")))
                    {
                        Place(ui, "in", 300f, 200f);
                        Place(ui, "in below", 300f, 300f);
                        // A route into the page, which is not recorded under the modal, is passed over.
                        ui.FocusRoute(ui.GetId("in"), FocusDirection.Down, To(ui, "page below"));
                    }
                }
            }
            ui.FocusExit("page", FocusDirection.Down, new FocusTarget.Block());
            ui.FocusRoute(ui.GetId("page"), FocusDirection.Down, new FocusTarget.Block());
        };
        EnterAt("page");
        _frames.TapGamepad(GamepadButton.DpadDown).Frame();
        Assert.Empty(StrokesLeft);
        _frames.Frame();
        Assert.Equal("page", _focused);

        modal = true;
        _frames.Frame(2);
        Assert.Equal("in", Press(GamepadButton.DpadDown));
        Assert.Equal("in below", Press(GamepadButton.DpadDown));

        // Closed, focus goes back to the page, whose block holds again.
        modal = false;
        _frames.Frame(2);
        Assert.Equal("page", _focused);
        Assert.Equal("page", Press(GamepadButton.DpadDown));
    }

    [Fact]
    public void A_modal_s_exits_do_not_reach_a_modal_opened_inside_its_group()
    {
        var inner = false;
        _body = ui =>
        {
            using (ui.Modal(ui.GetId("outer")))
            {
                using (ui.FocusGroup("outer group"))
                {
                    Place(ui, "outer", 0f, 0f);
                    if (inner)
                    {
                        using (ui.Modal(ui.GetId("inner")))
                        {
                            using (ui.FocusGroup("inner group", FocusOrder.Vertical))
                            {
                                Place(ui, "inner a", 300f, 0f, 300f, 40f);
                                Place(ui, "inner b", 300f, 50f, 40f, 20f);
                                Place(ui, "inner c", 300f, 80f, 300f, 40f);
                            }
                            Place(ui, "inner below", 300f, 300f);
                        }
                    }
                }
                ui.FocusExit("outer group", FocusDirection.Down, new FocusTarget.Block());
            }
        };
        _frames.Frame(2);
        EnterAt("outer");

        inner = true;
        _frames.Frame(2);
        Assert.Equal("inner a", Press(GamepadButton.DpadDown));
        Assert.Equal("inner b", Press(GamepadButton.DpadDown));
        Assert.Equal("inner c", Press(GamepadButton.DpadDown));
        // Off the inner order's end, the outer modal's block does not hold.
        Assert.Equal("inner below", Press(GamepadButton.DpadDown));
    }

    [Fact]
    public void On_the_frame_a_modal_opens_a_stroke_with_nothing_focused_still_lands_under_it()
    {
        // A known limit: stops recorded before the modal begins, on the frame it opens, are not yet under it.
        var modal = false;
        _body = ui =>
        {
            Place(ui, "page", 0f, 0f);
            if (modal)
            {
                using (ui.Modal(ui.GetId("modal")))
                    Place(ui, "in", 300f, 200f);
            }
        };
        EnterAt("page");

        modal = true;
        _frames.TapGamepad(GamepadButton.DpadDown).Frame();
        Assert.Empty(StrokesLeft);
        Assert.True(_frames.Frame(ui => ui.HasFocus(ui.GetId("page"))));
    }

    // Misuse

    [Fact]
    public void A_group_recorded_twice_in_a_frame_in_different_places_throws()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("a"))
            {
                using (ui.FocusGroup("x")) { }
            }
            using (ui.FocusGroup("x")) { }
        };

        Assert.Throws<InvalidOperationException>(() => _frames.Frame());
    }

    [Fact]
    public void A_group_recorded_twice_in_a_frame_in_different_orders_throws()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("x", FocusOrder.Vertical)) { }
            using (ui.FocusGroup("x")) { }
        };

        Assert.Throws<InvalidOperationException>(() => _frames.Frame());
    }

    [Fact]
    public void A_group_recorded_inside_itself_throws()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("x"))
            {
                using (ui.FocusGroup("y"))
                {
                    using (ui.FocusGroup("x")) { }
                }
            }
        };

        Assert.Throws<InvalidOperationException>(() => _frames.Frame());
    }

    [Fact]
    public void An_ordered_group_inside_another_throws()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("x", FocusOrder.Vertical))
            {
                using (ui.FocusGroup("y"))
                {
                    using (ui.FocusGroup("z", FocusOrder.Horizontal)) { }
                }
            }
        };

        Assert.Throws<InvalidOperationException>(() => _frames.Frame());
    }

    [Fact]
    public void An_ordered_group_in_a_layer_opened_inside_another_is_its_own()
    {
        _body = ui =>
        {
            using (ui.FocusGroup("page", FocusOrder.Vertical))
            {
                using (ui.Modal(ui.GetId("modal")))
                {
                    using (ui.FocusGroup("dialog", FocusOrder.Vertical)) { }
                }
            }
        };

        _frames.Frame(2);
    }

    [Fact]
    public void The_same_route_declared_twice_is_one_and_a_different_one_throws()
    {
        var second = "a";
        _body = ui =>
        {
            Place(ui, "from", 0f, 0f);
            ui.FocusRoute(ui.GetId("from"), FocusDirection.Down, To(ui, "a"));
            ui.FocusRoute(ui.GetId("from"), FocusDirection.Down, To(ui, second));
        };
        _frames.Frame();

        second = "b";
        Assert.Throws<InvalidOperationException>(() => _frames.Frame());
    }

    [Fact]
    public void A_different_exit_declared_twice_throws()
    {
        _body = ui =>
        {
            ui.FocusExit("g", FocusDirection.Down, new FocusTarget.Block());
            ui.FocusExit("g", FocusDirection.Down, new FocusTarget.ToGroup(ui.GetId("h")));
        };

        Assert.Throws<InvalidOperationException>(() => _frames.Frame());
    }
}
