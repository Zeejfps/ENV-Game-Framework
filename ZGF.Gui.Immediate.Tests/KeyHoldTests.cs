using ZGF.Gui.Immediate.Widgets;
using ZGF.KeyboardModule;

namespace ZGF.Gui.Immediate.Tests;

/// <summary><see cref="Ui.KeyHeld"/> asked inside a modal, as over a game whose Escape held opens a dialog over it that
/// Escape closes: reached once, a tap left to what is under it, and the key kept from the dialog until it is let go of.</summary>
public sealed class KeyHoldTests
{
    private const double Seconds = 0.75;

    private readonly UiFrames _frames;
    private bool _asking = true;
    private bool _menuOpen;
    private int _reached;
    private int _escapesUnder;

    public KeyHoldTests()
    {
        _frames = new UiFrames(new DefaultUiState(), body: ui =>
        {
            using (ui.Screen())
            using (ui.Modal(ui.GetId("game"), new Box { Width = Sizing.Grow(), Height = Sizing.Grow() }))
            {
                if (_asking && !_menuOpen && ui.KeyHeld(KeyboardKey.Escape, Seconds))
                {
                    _reached++;
                    _menuOpen = true;
                }
                // What is under the menu reads the keys after the hold: a game's page.
                if (ui.Input.IsKeyPressed(KeyboardKey.Escape))
                    _escapesUnder++;
            }
            using (ui.Dialog("menu", "Menu", ref _menuOpen))
            {
            }
        }) { FrameTime = 1f / 60f };
        _frames.Frame(2);
    }

    [Fact]
    public void Held_long_enough_inside_a_modal_it_is_reached_once()
    {
        _frames.Key(KeyboardKey.Escape).Frame();
        _frames.Wait(Seconds / 2).Frame();
        Assert.Equal(0, _reached);

        _frames.Wait(Seconds).Frame();
        _frames.Wait(Seconds * 2).Frame();

        Assert.Equal(1, _reached);
        Assert.True(_menuOpen);
    }

    [Fact]
    public void A_tap_is_left_to_what_is_under_and_reaches_nothing()
    {
        _frames.Key(KeyboardKey.Escape).Frame();
        _frames.ReleaseKey(KeyboardKey.Escape).Frame();
        _frames.Wait(Seconds * 2).Frame();

        Assert.Equal(0, _reached);
        Assert.Equal(1, _escapesUnder);
    }

    [Fact]
    public void Once_reached_its_repeats_do_not_close_the_dialog_it_opened_until_it_is_let_go_of()
    {
        _frames.Key(KeyboardKey.Escape).Frame();
        _frames.Wait(Seconds).Frame(2);
        Assert.True(_menuOpen);

        _frames.RepeatKey(KeyboardKey.Escape).Frame();
        _frames.RepeatKey(KeyboardKey.Escape).Frame();
        Assert.True(_menuOpen);

        _frames.ReleaseKey(KeyboardKey.Escape).Frame();
        _frames.Key(KeyboardKey.Escape).Frame(2);
        Assert.False(_menuOpen);
    }

    [Fact]
    public void A_hold_begun_on_a_frame_not_asking_does_not_count()
    {
        _asking = false;
        _frames.Key(KeyboardKey.Escape).Frame();
        _asking = true;
        _frames.RepeatKey(KeyboardKey.Escape).Frame();
        _frames.Wait(Seconds * 2).RepeatKey(KeyboardKey.Escape).Frame();

        Assert.Equal(0, _reached);
    }

    [Fact]
    public void A_hold_let_go_of_too_soon_starts_again_from_the_next_press()
    {
        _frames.Key(KeyboardKey.Escape).Frame();
        _frames.Wait(Seconds * 0.6).ReleaseKey(KeyboardKey.Escape).Frame();
        _frames.Key(KeyboardKey.Escape).Frame();
        _frames.Wait(Seconds * 0.6).Frame();
        Assert.Equal(0, _reached);

        _frames.Wait(Seconds * 0.6).Frame();
        Assert.Equal(1, _reached);
    }

    [Fact]
    public void The_frame_that_reaches_the_hold_is_drawn_though_nothing_else_happens()
    {
        _frames.Key(KeyboardKey.Escape).Frame();
        var now = _frames.Frame(ui => ui.RealTime);

        Assert.InRange(_frames.WakeAt, now, now + Seconds);
    }
}
