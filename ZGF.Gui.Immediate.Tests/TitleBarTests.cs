using ZGF.Desktop;
using ZGF.Geometry;

namespace ZGF.Gui.Immediate.Tests;

public sealed class TitleBarTests
{
    private const uint Background = 0xFF202428;
    private static readonly UiRect Buttons = new(262f, 0f, 138f, 30f);

    private static void TitleBarWithMenus(Ui ui)
    {
        using (ui.TitleBar("bar", new Box { Background = Background, Gap = 0f }))
        {
            ui.Leaf(ui.GetId("menus"), new Box { Width = 100f, Height = Sizing.Grow() });
            ui.TitleBarDragArea("drag");
        }
    }

    private static void TitleBarWithIcon(Ui ui)
    {
        using (ui.TitleBar("bar", new Box { Background = Background, Gap = 0f }))
        {
            ui.AppIcon(ui.Theme.IconSize);
            ui.TitleBarDragArea("drag");
        }
    }

    private static WindowIcon IconOfSizes(params int[] sizes)
    {
        var images = sizes
            .Select(size => new WindowIconImage(size, size, new byte[size * size * 4]))
            .ToList();
        return new WindowIcon(images);
    }

    private static UiFrames InTitleBar(Action<Ui> body)
    {
        return new UiFrames(new DefaultUiState(), width: 400f, body: body)
        {
            CanDrawTitleBar = true,
            CaptionButtons = Buttons,
        };
    }

    [Fact]
    public void A_title_bar_is_as_tall_as_the_caption_buttons_and_leaves_their_room_free()
    {
        var frames = InTitleBar(TitleBarWithMenus);

        frames.Frame();

        var bar = frames.RectOf("bar");
        Assert.Equal(new UiRect(0f, 0f, 400f, 30f), bar);
        Assert.Equal(Buttons.X, frames.RectOf("drag").Right);
    }

    [Fact]
    public void A_maximized_window_whose_top_is_off_the_screen_starts_its_title_bar_below_it_as_tall_as_the_caption_buttons()
    {
        var frames = InTitleBar(TitleBarWithMenus);
        frames.HiddenTop = 7f;

        frames.Frame(2);

        Assert.Equal(new UiRect(0f, 7f, 400f, Buttons.Height), frames.RectOf("bar"));
        Assert.Equal(7f, Assert.Single(frames.TitleBarDragAreas).Y);
    }

    [Fact]
    public void A_drag_area_takes_the_room_between_what_comes_before_it_and_the_caption_buttons()
    {
        var frames = InTitleBar(TitleBarWithMenus);

        frames.Frame(2);

        var area = Assert.Single(frames.TitleBarDragAreas);
        Assert.Equal(new UiRect(100f, 0f, Buttons.X - 100f, 30f), area);
    }

    [Fact]
    public void A_frame_with_a_title_bar_reports_its_color_and_one_without_reports_none()
    {
        var recordsTitleBar = true;
        var frames = InTitleBar(ui =>
        {
            if (recordsTitleBar)
                TitleBarWithMenus(ui);
        });

        frames.Frame();
        Assert.Equal(Background, frames.TitleBarBackground);

        recordsTitleBar = false;
        frames.Frame();
        Assert.Null(frames.TitleBarBackground);
        Assert.Empty(frames.TitleBarDragAreas);
    }

    [Fact]
    public void A_title_bar_sized_taller_than_the_caption_buttons_keeps_its_height_and_leaves_their_room_free()
    {
        var frames = InTitleBar(ui =>
        {
            using (ui.TitleBar("bar", new Box { Background = Background, Height = Sizing.Fixed(56f), Gap = 0f }))
                ui.TitleBarDragArea("drag");
        });

        frames.Frame(2);

        Assert.Equal(new UiRect(0f, 0f, 400f, 56f), frames.RectOf("bar"));
        Assert.Equal(new UiRect(0f, 0f, Buttons.X, 56f), Assert.Single(frames.TitleBarDragAreas));
    }

    [Fact]
    public void A_see_through_title_bar_reports_its_color_over_the_window_background()
    {
        var frames = InTitleBar(ui =>
        {
            ui.WindowBackground = 0xFF000000u;
            using (ui.TitleBar("bar", new Box { Background = 0x80FFFFFFu }))
            {
            }
        });

        frames.Frame();

        Assert.Equal(0xFF808080u, frames.TitleBarBackground);
    }

    [Fact]
    public void A_frame_reads_where_the_caption_buttons_are_and_how_much_of_the_window_is_off_the_screen()
    {
        UiRect? buttons = null;
        var hidden = 0f;
        var frames = InTitleBar(ui =>
        {
            buttons = ui.CaptionButtons;
            hidden = ui.HiddenTop;
        });
        frames.HiddenTop = 7f;

        frames.Frame();

        Assert.Equal(Buttons, buttons);
        Assert.Equal(7f, hidden);
    }

    [Fact]
    public void Caption_buttons_the_app_draws_are_listed_where_they_are_laid_out_and_read_their_state_from_the_platform()
    {
        var hovered = false;
        var pressed = false;
        var frames = InTitleBar(ui =>
        {
            using (ui.TitleBar("bar", new Box { Background = Background, Height = Sizing.Fixed(56f), Gap = 0f }))
            {
                ui.TitleBarDragArea("drag");
                using (ui.CaptionButton("min", CaptionButton.Minimize, new Box { Width = 46f, Height = Sizing.Grow() }))
                {
                }
                using (ui.CaptionButton("close", CaptionButton.Close, new Box { Width = 46f, Height = Sizing.Grow() }))
                {
                }
            }
            hovered = ui.IsCaptionButtonHovered(CaptionButton.Close);
            pressed = ui.IsCaptionButtonPressed(CaptionButton.Close);
        });
        frames.CaptionButtons = null;
        frames.CaptionButtonState = new CaptionButtonState(CaptionButton.Close, null);

        frames.Frame(2);

        Assert.Equal(
            [(CaptionButton.Minimize, new UiRect(308f, 0f, 46f, 56f)), (CaptionButton.Close, new UiRect(354f, 0f, 46f, 56f))],
            frames.TitleBarCaptionButtons);
        Assert.True(hovered);
        Assert.False(pressed);
    }

    [Fact]
    public void What_is_drawn_over_the_title_bar_takes_the_pointer_from_its_drag_area_and_caption_buttons()
    {
        var frames = InTitleBar(ui =>
        {
            using (ui.TitleBar("bar", new Box { Background = Background, Height = Sizing.Fixed(56f), Gap = 0f }))
            {
                ui.TitleBarDragArea("drag");
                using (ui.CaptionButton("close", CaptionButton.Close, new Box { Width = 46f, Height = Sizing.Grow() }))
                {
                }
            }
            // A panel sliding in from the right, over the close button and the end of the drag area.
            using (ui.Float(0f, 0f, 300f, 0f, new Box { Width = 100f, Height = 200f }, id: ui.GetId("panel")))
            {
            }
        });
        frames.CaptionButtons = null;

        frames.Frame(2);

        Assert.True(frames.TitleBarReaches(new PointF(100f, 20f)));
        Assert.False(frames.TitleBarReaches(new PointF(320f, 20f)));
        Assert.False(frames.TitleBarReaches(new PointF(380f, 20f)));
        Assert.False(frames.TitleBarReaches(new PointF(100f, 100f)));
    }

    [Fact]
    public void A_title_bar_that_drags_where_empty_moves_the_window_from_its_gaps_and_text_but_not_from_what_has_an_id()
    {
        var frames = InTitleBar(ui =>
        {
            using (ui.TitleBar("bar", new Box { Background = Background, Height = Sizing.Fixed(40f), Gap = 0f, AlignY = Align.Center },
                       dragsWhereEmpty: true))
            {
                ui.Leaf(ui.GetId("button"), new Box { Width = 60f, Height = 20f });
                using (ui.Row(new Box { Width = 100f, Height = 20f }))
                    ui.Text("crumbs");
            }
        });
        frames.CaptionButtons = null;

        frames.Frame(2);

        Assert.Single(frames.TitleBarDragAreas);
        Assert.False(frames.TitleBarReaches(new PointF(30f, 20f)));
        Assert.True(frames.TitleBarReaches(new PointF(30f, 4f)));
        Assert.True(frames.TitleBarReaches(new PointF(90f, 20f)));
        Assert.True(frames.TitleBarReaches(new PointF(300f, 20f)));
    }

    [Fact]
    public void Until_the_caption_buttons_are_known_a_title_bar_is_as_tall_as_a_menu_bar_and_spans_the_window()
    {
        var frames = InTitleBar(TitleBarWithMenus);
        frames.CaptionButtons = null;

        frames.Frame();

        var bar = frames.RectOf("bar");
        Assert.Equal(new DefaultUiState().Theme.MenuBarHeight, bar.Height);
        Assert.Equal(400f, frames.RectOf("drag").Right);
    }

    [Fact]
    public void The_window_icon_is_drawn_from_the_image_that_covers_its_size()
    {
        var frames = InTitleBar(TitleBarWithIcon);
        frames.WindowIcon = IconOfSizes(16, 32);

        frames.Frame(2);

        Assert.Equal(16, frames.Canvas.GetImageWidth("window-icon-16"));
    }

    [Fact]
    public void The_app_icon_drawn_large_keeps_an_image_of_its_own_beside_the_title_bars()
    {
        var frames = InTitleBar(ui =>
        {
            TitleBarWithIcon(ui);
            ui.AppIcon(64f);
        });
        frames.WindowIcon = IconOfSizes(16, 64);

        frames.Frame(2);

        Assert.Equal(16, frames.Canvas.GetImageWidth("window-icon-16"));
        Assert.Equal(64, frames.Canvas.GetImageWidth("window-icon-64"));
    }

    [Fact]
    public void Bringing_the_window_to_the_front_is_asked_of_the_frame_it_is_called_in_only()
    {
        var bringing = true;
        var frames = InTitleBar(ui =>
        {
            if (bringing)
                ui.BringWindowToFront();
        });

        frames.Frame();
        var asked = frames.FrontRequested;
        bringing = false;
        frames.Frame();

        Assert.True(asked);
        Assert.False(frames.FrontRequested);
    }

    [Fact]
    public void Without_a_window_icon_the_title_bar_has_no_icon()
    {
        var frames = InTitleBar(TitleBarWithIcon);

        frames.Frame(2);

        Assert.Equal(0f, Assert.Single(frames.TitleBarDragAreas).X);
    }

    [Theory]
    [InlineData(16, 16)]
    [InlineData(20, 32)]
    [InlineData(32, 32)]
    [InlineData(300, 256)]
    public void A_window_icon_picks_the_smallest_image_that_covers_the_size_or_else_its_largest(int pixels, int picked)
    {
        var icon = IconOfSizes(256, 16, 32, 48);

        Assert.Equal(picked, icon.PickImage(pixels)!.Value.Width);
    }
}
