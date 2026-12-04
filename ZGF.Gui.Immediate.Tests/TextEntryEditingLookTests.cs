using ZGF.Desktop;
using ZGF.Gui.Immediate.Testing;
using ZGF.Gui.Immediate.Widgets;

namespace ZGF.Gui.Immediate.Tests;

/// <summary>A field typed into through the built-in keyboard, in a theme that rings focus outside: the focused key holds the one
/// focus ring, and the field shows it is being edited by its border in the accent at the ring's width; once the keyboard closes
/// the field is ringed again as any focused field is.</summary>
public sealed class TextEntryEditingLookTests
{
    private const uint Ring = 0xFFFFFFFF;
    private const uint Accent = 0xFF00E5FF;

    private static readonly KeyboardWords Words = new("Space", "Shift", "Delete", "Done", "Search", "Enter", "Type", "Close",
        "Caret back", "Caret forward", "Letters", "Symbols", "Accents");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_field_being_typed_into_shows_the_accent_border_and_the_key_holds_the_only_ring(bool area)
    {
        var keyboard = new BuiltInKeyboard(Words, new KeyboardLook(KeyHeight: 40f, FontSize: 16f, Gap: 6f, Padding: 8f, MaxWidth: 1000f));
        var text = "dun";
        var state = new DefaultUiState { Theme = UiTheme.Dark with { FocusRingGap = 3f, FocusRingWidth = 2f, FocusRing = Ring, Accent = Accent } };
        var frames = new UiFrames(state, width: 1280f, height: 800f, body: ui =>
        {
            ui.TextEntry = keyboard;
            using (ui.Column(new Box { Width = Sizing.Grow(), Height = Sizing.Grow(), Padding = new Spacing(20f), Gap = 10f }))
            {
                if (area)
                    ui.TextArea("field", ref text, width: 300f);
                else
                    ui.TextField("field", ref text, width: 300f);
            }
        });
        frames.Frame().TapGamepad(GamepadButton.DpadDown).Frame(2);
        Assert.True(frames.Frame(ui => ui.HasFocus(ui.GetId("field"))));
        Assert.Contains(frames.Canvas.Rects, r => r.Inputs.Style.BorderColor.Top.Value == Ring);

        frames.TapGamepad(GamepadButton.A).Frame(3);
        Assert.True(frames.Frame(ui => ui.IsEnteringText));

        Assert.Single(frames.Canvas.Rects, r => r.Inputs.Style.BorderColor.Top.Value == Ring);
        var field = Assert.Single(frames.Canvas.Rects, r => r.Inputs.Style.BorderColor.Top.Value == Accent);
        Assert.Equal(2f, field.Inputs.Style.BorderSize.Top.Value);

        frames.TapGamepad(GamepadButton.B).Frame(3);
        Assert.False(frames.Frame(ui => ui.IsEnteringText));
        Assert.True(frames.Frame(ui => ui.HasFocus(ui.GetId("field"))));
        Assert.DoesNotContain(frames.Canvas.Rects, r => r.Inputs.Style.BorderColor.Top.Value == Accent);
        Assert.Contains(frames.Canvas.Rects, r => r.Inputs.Style.BorderColor.Top.Value == Ring);
    }
}
