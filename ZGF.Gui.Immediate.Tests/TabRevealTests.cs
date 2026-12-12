using ZGF.Gui.Immediate.Widgets;

namespace ZGF.Gui.Immediate.Tests;

/// <summary>A tab's reveal, how far in it is as its strip's owner opens or closes it, reaches the painter, held between 0
/// and 1; a tab given none is whole.</summary>
public sealed class TabRevealTests
{
    private readonly Dictionary<string, float> _painted = [];
    private readonly UiFrames _frames;
    private float _reveal;

    public TabRevealTests()
    {
        var state = new DefaultUiState { Theme = UiTheme.Dark with { TabPainter = Paint } };
        _frames = new UiFrames(state, body: Body);
    }

    private void Paint(Ui ui, in TabState state, in TabFace face)
    {
        _painted[face.Label] = face.Reveal;
        using (ui.Row(state.Id, new Box { Width = 80f, Height = 30f }))
        {
        }
    }

    private void Body(Ui ui)
    {
        using var screen = ui.Screen();
        using var strip = ui.TabStrip("tabs");
        strip.Tab("whole", selected: true);
        strip.Tab("opening", selected: false, reveal: _reveal);
    }

    [Theory]
    [InlineData(0.25f, 0.25f)]
    [InlineData(-1f, 0f)]
    [InlineData(3f, 1f)]
    public void The_painter_is_told_how_far_in_the_tab_is(float reveal, float told)
    {
        _reveal = reveal;
        _frames.Frame();

        Assert.Equal(1f, _painted["whole"]);
        Assert.Equal(told, _painted["opening"]);
    }
}
