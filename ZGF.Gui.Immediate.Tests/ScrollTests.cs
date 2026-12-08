using ZGF.Gui.Immediate.Widgets;

namespace ZGF.Gui.Immediate.Tests;

public sealed class ScrollTests
{
    private static void Strip(Ui ui)
    {
        using var screen = ui.Screen();
        using (ui.Scroll("strip", new Box { Direction = Direction.Horizontal, Gap = 0f }))
        {
            for (var i = 0; i < 10; i++)
                ui.Leaf(ui.GetId(i), new Box { Width = 100f, Height = 30f });
        }
    }

    [Fact]
    public void A_horizontal_scroll_fits_its_contents_height_and_the_wheel_moves_it_sideways()
    {
        var frames = new UiFrames(new DefaultUiState(), body: Strip).Frame(2);
        Assert.Equal(30f, frames.RectOf("strip").Height);

        frames.MovePointer(100f, 30f).Frame();
        frames.Wheel(-1).Frame(2);

        Assert.Equal(16f - 40f, frames.RectOf(ui => ui.GetId(0)).X);
    }

    [Fact]
    public void A_horizontal_scroll_stops_at_its_last_item()
    {
        var frames = new UiFrames(new DefaultUiState(), body: Strip).Frame();
        frames.MovePointer(100f, 30f).Frame();
        frames.Wheel(-100).Frame(2);

        Assert.Equal(384f, frames.RectOf(ui => ui.GetId(9)).Right, 0.01f);
    }

    [Fact]
    public void ScrollIntoView_brings_an_element_into_a_horizontal_scroll()
    {
        var frames = new UiFrames(new DefaultUiState(), body: Strip).Frame(2);

        Assert.True(frames.Frame(ui => ui.ScrollIntoView(ui.GetId("strip"), ui.GetId(6))));
        frames.Frame(2);

        Assert.Equal(384f, frames.RectOf(ui => ui.GetId(6)).Right, 0.01f);
    }

    [Fact]
    public void ScrollIntoView_brings_an_element_into_a_vertical_scroll()
    {
        var frames = new UiFrames(new DefaultUiState(), body: ui =>
        {
            using var screen = ui.Screen();
            using (ui.Scroll("column", new Box { Gap = 0f }))
            {
                for (var i = 0; i < 40; i++)
                    ui.Leaf(ui.GetId(i), new Box { Width = 10f, Height = 30f });
            }
        }).Frame(2);

        frames.Frame(ui => ui.ScrollIntoView(ui.GetId("column"), ui.GetId(20)));
        frames.Frame(2);

        Assert.Equal(284f, frames.RectOf(ui => ui.GetId(20)).Bottom, 0.01f);
    }

    [Fact]
    public void Posted_work_runs_at_the_start_of_the_next_frame()
    {
        var frames = new UiFrames(new DefaultUiState());
        var log = new List<string>();

        frames.Run(0f, ui => ui.Post(() => log.Add("posted")));
        frames.Run(0f, _ => log.Add("render"));

        Assert.Equal(["posted", "render"], log);
    }

    [Fact]
    public void A_picked_file_arrives_on_a_later_frame()
    {
        var frames = new UiFrames(new DefaultUiState());
        frames.FilePicker.Answer = "C:/a.dll";
        string? picked = null;

        frames.Run(0f, ui => ui.PickFile("Open", null, [new ZGF.Desktop.FileFilter("Assemblies", ["*.dll"])], path => picked = path));
        Assert.Null(picked);
        frames.Run(0f, _ => { });

        Assert.Equal("C:/a.dll", picked);
        Assert.Equal(["Open"], frames.FilePicker.Titles);
    }

    [Fact]
    public void Several_picked_files_arrive_together_on_a_later_frame()
    {
        var frames = new UiFrames(new DefaultUiState());
        frames.FilePicker.Answers = ["C:/a.dll", "C:/b.dll"];
        IReadOnlyList<string>? picked = null;

        frames.Run(0f, ui => ui.PickFiles("Add", null, [new ZGF.Desktop.FileFilter("Assemblies", ["*.dll"])], paths => picked = paths));
        Assert.Null(picked);
        frames.Run(0f, _ => { });

        Assert.Equal(["C:/a.dll", "C:/b.dll"], picked);
        Assert.Equal(["Add"], frames.FilePicker.Titles);
    }

    [Fact]
    public void A_picker_of_several_files_left_unanswered_cancels()
    {
        var frames = new UiFrames(new DefaultUiState());
        frames.FilePicker.Answer = "C:/a.dll";
        var called = false;

        frames.Run(0f, ui => ui.PickFiles("Add", null, null, _ => called = true));
        frames.Run(0f, _ => { });

        Assert.False(called);
        Assert.Equal(["Add"], frames.FilePicker.Titles);
    }
}
