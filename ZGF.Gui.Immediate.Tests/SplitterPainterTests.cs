using ZGF.Geometry;
using ZGF.Gui.Immediate.Widgets;

namespace ZGF.Gui.Immediate.Tests;

/// <summary>A theme's <see cref="UiTheme.SplitterPainter"/> draws the divider in its strip, told whether the pointer is
/// over it and whether it is held, while grabbing and dragging stay the split's.</summary>
public sealed class SplitterPainterTests
{
    private float _size = 100f;
    private readonly List<SplitterState> _painted = [];
    private readonly UiFrames _frames;

    public SplitterPainterTests()
    {
        var state = new DefaultUiState { Theme = UiTheme.Dark with { SplitterSize = 8f, SplitterPainter = Grip } };
        _frames = new UiFrames(state, body: Body);
    }

    private void Grip(Ui ui, in SplitterState state)
    {
        _painted.Add(state);
        ui.Leaf(ui.GetId("grip"), new Box { Width = Sizing.Grow(), Height = Sizing.Fixed(32f) });
    }

    private void Body(Ui ui)
    {
        using var screen = ui.Screen();
        using var split = ui.SplitPane("split", Direction.Horizontal, ref _size, minFirst: 50f, minSecond: 100f);
        using (split.First())
            ui.Leaf(ui.GetId("left"), new Box { Width = Sizing.Grow(), Height = Sizing.Grow() });
        using (split.Second())
            ui.Leaf(ui.GetId("right"), new Box { Width = Sizing.Grow(), Height = Sizing.Grow() });
    }

    [Fact]
    public void What_it_draws_sits_in_the_strip_between_the_panes()
    {
        _frames.Frame(2);

        var grip = _frames.RectOf("grip");
        Assert.Equal(_frames.RectOf("left").Right, grip.X);
        Assert.Equal(8f, grip.Width);
        Assert.Equal(_frames.RectOf("right").X, grip.Right);
        Assert.True(_painted[^1].Horizontal);
        Assert.False(_painted[^1].Hovered);
    }

    [Fact]
    public void It_is_told_the_pointer_is_over_it_and_then_that_it_is_held()
    {
        var grip = _frames.Frame(2).RectOf("grip");
        var at = new PointF(grip.X + 4f, 150f);

        _frames.MovePointer(at.X, at.Y).Frame(2);
        Assert.True(_painted[^1].Hovered);

        _frames.Drag(at, new PointF(at.X + 50f, at.Y)).Frame();
        Assert.True(_painted[^1].Held);

        _frames.Release().Frame(2);
        Assert.Equal(150f, _size, 0.01f);
    }
}
