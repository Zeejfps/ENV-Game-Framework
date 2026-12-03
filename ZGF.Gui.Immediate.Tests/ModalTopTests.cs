using ZGF.Gui.Immediate.Widgets;

namespace ZGF.Gui.Immediate.Tests;

public sealed class ModalTopTests
{
    [Fact]
    public void A_modal_starting_under_a_bar_leaves_the_bar_pressable_and_covers_what_is_below_it()
    {
        var barPressed = 0;
        var pagePressed = 0;
        var frames = new UiFrames(new DefaultUiState(), width: 400f, height: 300f, body: ui =>
        {
            using (ui.Column(new Box { Width = Sizing.Grow(), Height = Sizing.Grow(), Gap = 0f }))
            {
                using (ui.Row(new Box { Width = Sizing.Grow(), Height = Sizing.Fixed(40f) }))
                {
                    if (ui.Button("Bar", id: "bar"))
                        barPressed++;
                }
                if (ui.Button("Page", id: "page"))
                    pagePressed++;
            }
            using (ui.Modal(ui.GetId("modal"), top: 40f))
            {
            }
        });

        frames.Frame(2);
        var modal = frames.RectOf("modal");
        frames.Click(frames.RectOf("bar"));
        frames.Click(frames.RectOf("page"));

        Assert.Equal(new UiRect(0f, 40f, 400f, 260f), modal);
        Assert.Equal(1, barPressed);
        Assert.Equal(0, pagePressed);
    }
}
