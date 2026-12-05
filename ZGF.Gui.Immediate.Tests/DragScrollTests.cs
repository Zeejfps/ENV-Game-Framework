using ZGF.Gui.Immediate.Widgets;

namespace ZGF.Gui.Immediate.Tests;

/// <summary>With <see cref="Ui.PointerDragScrolls"/>, a drag scrolls what it is over, as a finger does, and goes on
/// when let go of.</summary>
public sealed class DragScrollTests
{
    private const float Row = 50f;
    private const float View = 300f;

    private sealed class Seen
    {
        public int Clicks;
        public bool Hovered;
        public float Slider = 0.5f;
    }

    private static (UiFrames Frames, Seen Seen) Page(bool drags = true, bool shelf = false, bool slider = false)
    {
        var seen = new Seen();
        var frames = new UiFrames(new DefaultUiState(), width: 400f, height: 400f, body: ui =>
        {
            ui.PointerDragScrolls = drags;
            using var screen = ui.Screen();
            using (ui.Scroll("page", new Box { Width = Sizing.Grow(), Height = View, Gap = 0f, Padding = new Spacing(0f) }))
            {
                if (shelf)
                {
                    using (ui.Scroll("shelf", ScrollAxes.Horizontal, new Box { Width = Sizing.Grow(), Height = Row, Gap = 0f }, showBars: false))
                    {
                        for (var i = 0; i < 10; i++)
                            ui.Leaf(ui.GetId("card-" + i), new Box { Width = 100f, Height = Row });
                    }
                }
                if (slider)
                    ui.Slider("slider", ref seen.Slider, 0f, 1f, Sizing.Grow());
                var button = ui.Interact("button");
                if (button.Clicked)
                    seen.Clicks++;
                seen.Hovered = button.Hovered;
                ui.Leaf(button.Id, new Box { Width = Sizing.Grow(), Height = Row });
                for (var i = 0; i < 20; i++)
                    ui.Leaf(ui.GetId("row-" + i), new Box { Width = Sizing.Grow(), Height = Row });
            }
        });
        frames.FrameTime = 1f / 60f;
        frames.Frame(2);
        return (frames, seen);
    }

    private static float OffsetY(UiFrames frames, string id) => frames.Frame(ui => ui.ScrollOffset(ui.GetId(id)).Y);

    private static float OffsetX(UiFrames frames, string id) => frames.Frame(ui => ui.ScrollOffset(ui.GetId(id)).X);

    /// <summary>Drags from (<paramref name="x"/>, <paramref name="y"/>) by (<paramref name="dx"/>, <paramref name="dy"/>)
    /// in <paramref name="steps"/> frames, holding on.</summary>
    private static void Drag(UiFrames frames, float x, float y, float dx, float dy, int steps = 10)
    {
        frames.MovePointer(x, y).Frame();
        frames.Press().Frame();
        for (var i = 1; i <= steps; i++)
            frames.MovePointer(x + dx * i / steps, y + dy * i / steps).Frame();
    }

    [Fact]
    public void Off_by_default_a_drag_moves_nothing_and_a_press_clicks()
    {
        var (frames, seen) = Page(drags: false);
        var button = frames.RectOf("button");
        Drag(frames, 200f, 200f, 0f, -100f);
        frames.Release().Frame();
        Assert.Equal(0f, OffsetY(frames, "page"));

        frames.MovePointer(button).Frame().Press().Frame().Release().Frame();
        Assert.Equal(1, seen.Clicks);
    }

    [Fact]
    public void A_drag_past_the_slop_moves_the_content_with_the_pointer()
    {
        var (frames, _) = Page();
        // Taken at the first step past the slop, 12 points in, from where the content stood then.
        Drag(frames, 200f, 250f, 0f, -120f);
        Assert.Equal(108f, OffsetY(frames, "page"), 0.5f);
        frames.MovePointer(200f, 250f - 60f).Frame();
        Assert.Equal(48f, OffsetY(frames, "page"), 0.5f);
    }

    [Fact]
    public void A_wobble_inside_the_slop_moves_nothing_and_still_clicks()
    {
        var (frames, seen) = Page();
        var button = frames.RectOf("button");
        var x = button.X + button.Width / 2;
        var y = button.Y + button.Height / 2;
        Drag(frames, x, y, 4f, -4f, steps: 2);
        frames.Release().Frame();

        Assert.Equal(0f, OffsetY(frames, "page"));
        Assert.Equal(1, seen.Clicks);
    }

    [Fact]
    public void A_drag_from_a_button_scrolls_without_clicking_it_or_lighting_it()
    {
        var (frames, seen) = Page();
        var button = frames.RectOf("button");
        Drag(frames, button.X + 50f, button.Y + 25f, 0f, -40f, steps: 8);
        // Still over the button, which the content carried up under the finger, it does not light.
        Assert.False(seen.Hovered);
        frames.Release().Frame();

        Assert.Equal(0, seen.Clicks);
        Assert.True(OffsetY(frames, "page") > 0f);
    }

    [Fact]
    public void A_drag_stops_at_the_ends_and_moves_back_at_once()
    {
        var (frames, _) = Page();
        Drag(frames, 200f, 100f, 0f, 150f);
        Assert.Equal(0f, OffsetY(frames, "page"));
        frames.MovePointer(200f, 100f + 150f - 30f).Frame();
        Assert.Equal(30f, OffsetY(frames, "page"), 1f);
    }

    [Fact]
    public void A_sideways_drag_moves_the_shelf_and_an_upward_one_the_page()
    {
        var (frames, _) = Page(shelf: true);
        var shelf = frames.RectOf("shelf");
        var y = shelf.Y + shelf.Height / 2;
        Drag(frames, 300f, y, -100f, 5f);
        frames.Release().Frame(60);
        Assert.True(OffsetX(frames, "shelf") > 50f);
        Assert.Equal(0f, OffsetY(frames, "page"));

        Drag(frames, 300f, y, 5f, -100f);
        frames.Release().Frame(60);
        Assert.True(OffsetY(frames, "page") > 50f);
    }

    [Fact]
    public void A_fast_release_flings_on_and_slows_to_a_stop_never_past_the_end()
    {
        var (frames, _) = Page();
        Drag(frames, 200f, 290f, 0f, -200f, steps: 4);
        var held = OffsetY(frames, "page");
        frames.Release().Frame(3);
        var going = OffsetY(frames, "page");
        Assert.True(going > held + 20f);

        frames.Frame(240);
        var stopped = OffsetY(frames, "page");
        frames.Frame(30);
        Assert.Equal(stopped, OffsetY(frames, "page"));
        var max = frames.Frame(ui => ui.ScrollMax(ui.GetId("page")).Y);
        Assert.True(stopped <= max);
    }

    [Fact]
    public void A_slow_release_stops_where_it_is()
    {
        var (frames, _) = Page();
        Drag(frames, 200f, 250f, 0f, -60f);
        frames.Frame(20);
        var held = OffsetY(frames, "page");
        frames.Release().Frame(30);
        Assert.Equal(held, OffsetY(frames, "page"));
    }

    [Fact]
    public void A_press_during_a_fling_stops_it_and_presses_nothing()
    {
        var (frames, seen) = Page();
        Drag(frames, 200f, 290f, 0f, -150f, steps: 3);
        frames.Release().Frame(2);
        frames.MovePointer(200f, 200f).Press().Frame();
        var caught = OffsetY(frames, "page");
        frames.Frame(10);
        Assert.Equal(caught, OffsetY(frames, "page"));
        frames.Release().Frame();
        Assert.Equal(0, seen.Clicks);
    }

    [Fact]
    public void A_drag_from_a_slider_moves_the_slider_not_the_page()
    {
        var (frames, seen) = Page(slider: true);
        var slider = frames.RectOf("slider");
        var y = slider.Y + slider.Height / 2;
        Drag(frames, slider.X + slider.Width / 2, y, 60f, -40f);
        frames.Release().Frame();

        Assert.Equal(0f, OffsetY(frames, "page"));
        Assert.True(seen.Slider > 0.5f);
    }
}
