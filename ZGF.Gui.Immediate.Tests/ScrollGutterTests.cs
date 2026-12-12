namespace ZGF.Gui.Immediate.Tests;

/// <summary>A scroll keeps its bar's gutter only while it overflows, unless asked to keep it always, so the width of
/// what it holds doesn't change as it starts overflowing.</summary>
public sealed class ScrollGutterTests
{
    private static readonly float Gutter = UiTheme.Dark.ScrollBarWidth + 2 * UiTheme.Dark.ScrollBarInset;

    private static float RowWidth(ScrollGutter gutter, int rows)
    {
        var frames = new UiFrames(new DefaultUiState());
        float Draw() => frames.Run(1f / 60f, ui =>
        {
            using (ui.Scroll("list", ScrollAxes.Vertical, gutter: gutter))
            {
                for (var i = 0; i < rows; i++)
                    ui.Leaf(ui.GetId(i), new Box { Width = Sizing.Grow(), Height = 40f });
            }
            return ui.TryGetRect(ui.GetId(0), out var rect) ? rect.Width : float.NaN;
        });

        Draw();
        Draw();
        return Draw();
    }

    [Fact]
    public void Content_that_fits_has_the_whole_width_while_the_gutter_is_kept_only_while_overflowing()
    {
        Assert.Equal(400f, RowWidth(ScrollGutter.WhileOverflowing, 2), 0.01f);
    }

    [Fact]
    public void Content_that_fits_leaves_the_gutter_when_it_is_kept_always()
    {
        Assert.Equal(400f - Gutter, RowWidth(ScrollGutter.Always, 2), 0.01f);
    }

    [Fact]
    public void Content_is_as_wide_overflowing_as_fitting_when_the_gutter_is_kept_always()
    {
        Assert.Equal(RowWidth(ScrollGutter.Always, 2), RowWidth(ScrollGutter.Always, 40), 0.01f);
    }
}
