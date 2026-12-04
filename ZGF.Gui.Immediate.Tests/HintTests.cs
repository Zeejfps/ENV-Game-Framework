using ZGF.Desktop;
using ZGF.Gui.Immediate.Testing;
using ZGF.Gui.Immediate.Widgets;

namespace ZGF.Gui.Immediate.Tests;

public sealed class HintTests
{
    private static readonly UsualHintLabels Labels = new("Select", "Back", "Options", "Type");

    private readonly UiFrames _frames;
    private Action<Ui> _body = static _ => { };

    public HintTests() => _frames = new UiFrames(new DefaultUiState(), body: ui => _body(ui));

    private IReadOnlyList<GamepadHint> Shown() => _frames.Frame(ui => ui.Hints.ToArray());

    [Fact]
    public void A_hint_recorded_shows_from_the_next_frame_which_it_asks_for()
    {
        _body = ui => ui.Hint(GamepadButton.X, "Star");
        _frames.Frame();

        Assert.True(_frames.UpdateRequested);
        Assert.Equal([new GamepadHint(GamepadButton.X, "Star")], Shown());
    }

    [Fact]
    public void Hints_stop_showing_the_frame_after_they_stop_being_recorded()
    {
        _body = ui => ui.Hint(GamepadButton.X, "Star");
        _frames.Frame(2);

        _body = static _ => { };
        _frames.Frame();

        Assert.Empty(Shown());
    }

    [Fact]
    public void Hints_are_in_button_order_and_the_last_for_a_button_wins()
    {
        _body = ui =>
        {
            ui.Hint(GamepadButton.Y, "Search");
            ui.Hint(GamepadButton.B, "Back");
            ui.Hint(GamepadButton.A, "Select");
            ui.Hint(GamepadButton.A, "Open");
        };
        _frames.Frame();

        Assert.Equal([new GamepadHint(GamepadButton.A, "Open"), new GamepadHint(GamepadButton.B, "Back"), new GamepadHint(GamepadButton.Y, "Search")],
            Shown());
    }

    [Fact]
    public void Hints_under_a_modal_do_not_show()
    {
        _body = ui =>
        {
            ui.Hint(GamepadButton.X, "Star");
            using (ui.Modal(ui.GetId("modal")))
                ui.Hint(GamepadButton.A, "Confirm");
        };
        _frames.Frame(2);

        Assert.Equal([new GamepadHint(GamepadButton.A, "Confirm")], Shown());
    }

    [Fact]
    public void From_the_frame_a_modal_opens_only_its_hints_count_and_the_pages_come_back_the_frame_it_closes()
    {
        var modal = false;
        _body = ui =>
        {
            ui.Hint(GamepadButton.X, "Star");
            if (!modal) return;
            using (ui.Modal(ui.GetId("modal")))
                ui.Hint(GamepadButton.A, "Confirm");
        };
        _frames.Frame(2);
        Assert.Equal([new GamepadHint(GamepadButton.X, "Star")], Shown());

        modal = true;
        _frames.Frame();
        Assert.Equal([new GamepadHint(GamepadButton.A, "Confirm")], Shown());

        modal = false;
        _frames.Frame();
        Assert.Equal([new GamepadHint(GamepadButton.X, "Star")], Shown());
    }

    [Fact]
    public void A_page_recorded_after_its_modal_still_does_not_count()
    {
        _body = ui =>
        {
            using (ui.Modal(ui.GetId("modal")))
                ui.Hint(GamepadButton.A, "Confirm");
            ui.Hint(GamepadButton.X, "Star");
            ui.NoHint(GamepadButton.A);
        };
        _frames.Frame();

        Assert.Equal([new GamepadHint(GamepadButton.A, "Confirm")], Shown());
    }

    [Fact]
    public void A_usual_hint_needs_labels_and_never_replaces_one_said_outright()
    {
        _body = ui => ui.Hint(UsualHint.Cancel);
        _frames.Frame(2);
        Assert.Empty(Shown());

        _frames.Frame(ui => ui.UsualHintLabels = Labels);
        _body = ui =>
        {
            ui.Hint(GamepadButton.B, "Close");
            ui.Hint(UsualHint.Cancel);
            ui.Hint(UsualHint.ContextMenu);
        };
        _frames.Frame();

        Assert.Equal([new GamepadHint(GamepadButton.B, "Close"), new GamepadHint(GamepadButton.Menu, "Options")], Shown());
    }

    [Fact]
    public void A_focused_button_says_A_selects_it_and_an_unfocused_one_says_nothing()
    {
        var id = 0;
        _body = ui =>
        {
            ui.UsualHintLabels = Labels;
            id = ui.GetId("button");
            ui.Pressable(id, enabled: true, out _, out _);
        };
        _frames.Frame(2);
        Assert.Empty(Shown());

        _frames.Frame(ui => ui.Focus(id, takesText: false));
        _frames.Frame();

        Assert.Equal([new GamepadHint(GamepadButton.A, "Select")], Shown());
    }

    [Fact]
    public void The_focused_element_with_a_context_menu_says_Menu_opens_it()
    {
        var id = 0;
        _body = ui =>
        {
            ui.UsualHintLabels = Labels;
            id = ui.GetId("item");
            ui.Pressable(id, enabled: true, out _, out _);
            ui.ContextMenuAsked(id);
        };
        _frames.Frame();
        _frames.Frame(ui => ui.Focus(id, takesText: false));
        _frames.Frame();

        Assert.Equal([new GamepadHint(GamepadButton.A, "Select"), new GamepadHint(GamepadButton.Menu, "Options")], Shown());
    }

    [Fact]
    public void A_dialog_says_B_closes_it_and_hides_the_page_under_it()
    {
        var open = true;
        _body = ui =>
        {
            ui.UsualHintLabels = Labels;
            ui.Hint(GamepadButton.X, "Star");
            using (ui.Dialog("dialog", "Title", ref open))
            {
            }
        };
        _frames.Frame(2);

        Assert.Equal([new GamepadHint(GamepadButton.B, "Back")], Shown());
    }

    [Fact]
    public void No_hint_takes_back_a_buttons_hint_usual_ones_included_until_one_is_said_outright()
    {
        var id = 0;
        var again = false;
        _body = ui =>
        {
            ui.UsualHintLabels = Labels;
            id = ui.GetId("card");
            ui.Pressable(id, enabled: true, out _, out _);
            ui.NoHint(GamepadButton.A);
            ui.Hint(UsualHint.Activate);
            ui.Hint(GamepadButton.X, "Star");
            if (again)
                ui.Hint(GamepadButton.A, "Open");
        };
        _frames.Frame();
        _frames.Frame(ui => ui.Focus(id, takesText: false));
        _frames.Frame();
        Assert.Equal([new GamepadHint(GamepadButton.X, "Star")], Shown());

        again = true;
        _frames.Frame();
        Assert.Equal([new GamepadHint(GamepadButton.A, "Open"), new GamepadHint(GamepadButton.X, "Star")], Shown());
    }
}
