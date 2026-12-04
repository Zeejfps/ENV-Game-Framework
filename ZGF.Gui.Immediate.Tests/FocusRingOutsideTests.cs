using ZGF.Gui.Immediate.Widgets;
using ZGF.KeyboardModule;

namespace ZGF.Gui.Immediate.Tests;

/// <summary>A theme with a <see cref="UiTheme.FocusRingGap"/> rings focus outside a widget: over its content, outside its own
/// clip, over a band of the gap color, and a text field so themed keeps its own border and is ringed the same way.</summary>
public sealed class FocusRingOutsideTests
{
    private const uint Ring = 0xFFFAFAFA;
    private const uint Gap = 0xFF0A0A0A;
    private const uint Picture = 0xFF17CDFF;
    private const float Side = 100f;

    private static readonly UiTheme Outside = UiTheme.Dark with
    {
        FocusRing = Ring,
        FocusRingWidth = 4f,
        FocusRingGap = 3f,
        FocusRingGapColor = Gap,
    };

    [Fact]
    public void A_focused_clipping_widget_is_ringed_outside_its_edge_after_what_it_holds()
    {
        var frames = new UiFrames<DefaultUiState>(new DefaultUiState { Theme = Outside }, width: 400f, body: ui =>
        {
            using var screen = ui.Screen();
            using (ui.Column(new Box { Padding = new Spacing(40f) }))
            {
                var press = ui.Pressable("tile", enabled: true, out _, out var ring);
                using (ui.Box(press.Id, new Box { Width = Side, Height = Side, Radius = 12f, Clip = true }))
                {
                    ui.Leaf(new Box { Width = Side, Height = Side, Background = Picture });
                    if (ring)
                        ui.FocusRing(12f);
                }
            }
        });
        frames.Frame();
        frames.Key(KeyboardKey.Tab).Frame().Frame();

        var rects = frames.Canvas.Rects;
        var picture = rects.Single(r => r.Inputs.Style.BackgroundColor == Picture);
        var ring = rects.Single(r => r.Inputs.Style.BorderColor.Top.Value == Ring);
        var gap = rects.Single(r => r.Inputs.Style.BorderColor.Top.Value == Gap);
        Assert.Equal(Side + 2f * 7f, ring.Inputs.Position.Width);
        Assert.Equal(4f, ring.Inputs.Style.BorderSize.Top.Value);
        Assert.Equal(12f + 7f, ring.Inputs.Style.BorderRadius.TopLeft.Value);
        Assert.Equal(Side + 2f * 3f, gap.Inputs.Position.Width);
        Assert.Equal(3f, gap.Inputs.Style.BorderSize.Top.Value);
        Assert.True(ring.Sequence > picture.Sequence, "The ring is drawn over the picture.");
        // Not cut by the widget's own clip, which the picture is.
        Assert.True(ring.Clip == null || ring.Clip.Value.Width > Side + 2f * 7f - 0.5f);
    }

    [Fact]
    public void Without_a_gap_the_ring_stays_inside_the_widget()
    {
        var frames = new UiFrames<DefaultUiState>(new DefaultUiState { Theme = Outside with { FocusRingGap = 0f } }, width: 400f, body: ui =>
        {
            using var screen = ui.Screen();
            var press = ui.Pressable("tile", enabled: true, out _, out var ring);
            using (ui.Box(press.Id, new Box { Width = Side, Height = Side }))
            {
                if (ring)
                    ui.FocusRing(0f);
            }
        });
        frames.Frame();
        frames.Key(KeyboardKey.Tab).Frame().Frame();

        var ring = frames.Canvas.Rects.Single(r => r.Inputs.Style.BorderColor.Top.Value == Ring);
        Assert.Equal(Side, ring.Inputs.Position.Width);
    }

    [Fact]
    public void A_focused_text_field_keeps_its_border_and_is_ringed_outside()
    {
        var text = "";
        var frames = new UiFrames<DefaultUiState>(new DefaultUiState { Theme = Outside }, width: 400f, body: ui =>
        {
            using var screen = ui.Screen();
            using (ui.Column(new Box { Padding = new Spacing(40f) }))
                ui.TextField("name", ref text, width: Sizing.Fixed(200f));
        });
        frames.Frame();
        frames.Key(KeyboardKey.Tab).Frame().Frame();

        var rects = frames.Canvas.Rects;
        var field = rects.Single(r => r.Inputs.Position.Width == 200f);
        Assert.Equal(Outside.Border, field.Inputs.Style.BorderColor.Top.Value);
        var ring = rects.Single(r => r.Inputs.Style.BorderColor.Top.Value == Ring);
        Assert.Equal(200f + 2f * 7f, ring.Inputs.Position.Width);
    }
}
