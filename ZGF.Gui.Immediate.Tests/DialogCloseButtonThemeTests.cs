using ZGF.Gui.Immediate.Widgets;
using ZGF.KeyboardModule;

namespace ZGF.Gui.Immediate.Tests;

/// <summary>A theme without dialog close buttons (<see cref="UiTheme.DialogCloseButton"/>) draws no cross on a dialog, which
/// Escape still closes.</summary>
public sealed class DialogCloseButtonThemeTests
{
    private bool _open = true;

    private UiFrames Frames(bool closeButtons) => new(new DefaultUiState { Theme = UiTheme.Dark with { DialogCloseButton = closeButtons } },
        width: 800f, height: 600f, body: ui =>
        {
            using var dialog = ui.Dialog("dialog", "Settings", ref _open);
            if (dialog.IsOpen)
                ui.Button("OK");
        });

    private static bool CloseDrawn(UiFrames frames) =>
        frames.Frame(ui => ui.TryGetRect(UiWidgets.CloseButtonId(ui.GetId("dialog")), out _));

    [Fact]
    public void A_theme_without_close_buttons_draws_none_and_Escape_still_closes()
    {
        var frames = Frames(closeButtons: false);
        frames.Frame(2);
        Assert.False(CloseDrawn(frames));

        frames.Key(KeyboardKey.Escape).Frame();
        Assert.False(_open);
    }

    [Fact]
    public void By_default_a_dialog_has_its_close_button()
    {
        var frames = Frames(closeButtons: true);
        frames.Frame(2);
        Assert.True(CloseDrawn(frames));
    }
}
