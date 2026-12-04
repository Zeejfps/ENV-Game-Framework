using ZGF.Desktop;
using ZGF.Gui.Immediate.Widgets;

namespace ZGF.Gui.Immediate.Tests;

/// <summary>A layer closing gives focus back to what had it before it opened, unless focus has since gone to a stop still
/// recorded, as in a layer opened as it closed.</summary>
public sealed class LayerFocusHandOverTests
{
    private bool _menu;
    private bool _keys;
    private bool _focusKey;

    private UiFrames<DefaultUiState> Frames() => new(new DefaultUiState(), width: 400f, height: 300f, body: ui =>
    {
        using var screen = ui.Screen();
        ui.Button("Page", id: "page");
        if (_menu)
        {
            using (ui.Modal(ui.GetId("menu")))
                ui.Button("Keyboard", id: "menu-keyboard");
        }
        if (_keys)
        {
            using (ui.Modal(ui.GetId("keys")))
            {
                var id = ui.GetId("key-q");
                ui.Pressable(id, enabled: true, out _, out _);
                ui.Leaf(id, new Box { Width = 20f, Height = 20f });
                if (_focusKey)
                {
                    ui.Focus(id, takesText: false);
                    _focusKey = false;
                }
            }
        }
    });

    [Fact]
    public void A_layer_opened_as_another_closes_keeps_the_focus_it_took()
    {
        var frames = Frames();
        frames.Frame();
        frames.Frame(ui => ui.Focus(ui.GetId("page"), takesText: false));
        _menu = true;
        frames.Frame(2);

        // The menu's last frame opens the keyboard, which focuses its key; the menu is gone the frame after.
        _keys = true;
        _focusKey = true;
        frames.Frame();
        _menu = false;
        frames.Frame(3);

        Assert.True(frames.Frame(ui => ui.HasFocus(ui.GetId("key-q"))));
    }

    [Fact]
    public void A_layer_closing_gives_focus_back_to_what_had_it()
    {
        var frames = Frames();
        frames.Frame();
        frames.Frame(ui => ui.Focus(ui.GetId("page"), takesText: false));
        _menu = true;
        frames.Frame(2);
        _menu = false;
        frames.Frame(2);

        Assert.True(frames.Frame(ui => ui.HasFocus(ui.GetId("page"))));
    }
}
