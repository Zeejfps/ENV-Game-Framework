using System.Runtime.InteropServices;
using ZGF.Desktop;
using ZGF.Geometry;

namespace ZGF.Gui.Immediate;

public abstract partial class Ui
{
    private const string WindowIconImagePrefix = "window-icon-";

    private readonly List<int> _titleBarDragAreas = new();
    private readonly List<(CaptionButton Button, int Id)> _captionButtons = new();
    private readonly Dictionary<int, ShownWindowIconImage> _windowIconImages = new();

    /// <summary>The icon the platform shows for the window, which <see cref="AppIcon"/> draws; null
    /// until the app sets one.</summary>
    internal WindowIcon? WindowIcon { get; set; }

    /// <summary>Whether the app has given the window an icon for <see cref="AppIcon"/> to draw.</summary>
    public bool HasWindowIcon => WindowIcon != null;

    /// <summary>Whether the window lets what is recorded reach under its native title bar, with
    /// <see cref="TitleBar(int, Box)"/>; false where the platform keeps the title bar to itself.</summary>
    public bool CanDrawTitleBar { get; internal set; }

    /// <summary>Which of the caption buttons the frame draws (<see cref="CaptionButton(int, CaptionButton, Box)"/>)
    /// the pointer is over and holds down, as the platform tells: none while the frame draws none.</summary>
    internal CaptionButtonState CaptionButtonState { get; set; }

    /// <summary>Where the platform draws its caption buttons over the title bar, in UI points; null while
    /// the window's content does not reach under its title bar. What is drawn over the window rather than
    /// in a <see cref="TitleBar(int, Box)"/>, such as a float, keeps clear of it with this.</summary>
    public UiRect? CaptionButtons { get; internal set; }

    /// <summary>How much of the window, from its top, lies off the screen, in UI points, as for a
    /// maximized window whose content reaches under its title bar: the content starts below it, and so
    /// should what floats at the window's top.</summary>
    public float HiddenTop { get; internal set; }

    /// <summary>The color of the title bar recorded this frame, or null when none was, and the window's
    /// title bar gets its own strip again.</summary>
    internal uint? TitleBarBackground { get; private set; }

    public Scope TitleBar(string id, Box box = default, bool dragsWhereEmpty = false) => TitleBar(GetId(id), box, dragsWhereEmpty);

    /// <summary>A row in the window's native title bar, as tall as it unless <paramref name="box"/> sizes
    /// it taller, the caption buttons then keeping to its top, that leaves the room of the platform's
    /// caption buttons free at its end. Record it at the top of the window, every frame the
    /// title bar should hold it, while <see cref="CanDrawTitleBar"/>: the window's content reaches under
    /// its title bar while one is recorded. The caption buttons are drawn on its background, over the
    /// window's where that is see-through. Mark where it
    /// moves the window with <see cref="TitleBarDragArea(int, Box)"/>, or, <paramref name="dragsWhereEmpty"/>, let it move the
    /// window wherever nothing recorded with an id is over it, as the gaps around and between its text and its buttons,
    /// the way a native title bar's empty room does.</summary>
    public Scope TitleBar(int id, Box box = default, bool dragsWhereEmpty = false)
    {
        TitleBarBackground = OverWindow(box.Background ?? WindowBackground);
        if (dragsWhereEmpty)
            _titleBarDragAreas.Add(id);
        var padding = box.Padding ?? default;
        return Row(id, box with
        {
            Height = box.Height ?? Sizing.Fixed(TitleBarHeight()),
            Padding = LeaveCaptionButtonsFree(padding),
        });
    }

    /// <summary><paramref name="color"/> as it shows over the window's background, opaque, as the
    /// platform draws the caption buttons on an opaque color.</summary>
    private uint OverWindow(uint color)
    {
        var alpha = (color >> 24) & 0xFFu;
        if (alpha == 0xFFu)
            return color;
        return UiColor.Mix(WindowBackground | 0xFF000000u, color | 0xFF000000u, alpha / 255f);
    }

    /// <summary>As tall as the caption buttons: a maximized window's keeps the height it has while
    /// the window is not maximized, below the part of the window off the screen.</summary>
    private float TitleBarHeight()
    {
        if (CaptionButtons == null)
            return Theme.MenuBarHeight;
        return CaptionButtons.Value.Height;
    }

    private Spacing LeaveCaptionButtonsFree(Spacing padding)
    {
        if (CaptionButtons == null)
            return padding;
        var buttonsWidth = Width - CaptionButtons.Value.X;
        return padding with { Right = padding.Right + buttonsWidth };
    }

    public void TitleBarDragArea(string id, Box box = default) => TitleBarDragArea(GetId(id), box);

    /// <summary>An empty part of a <see cref="TitleBar(int, Box)"/>, growing to the room it is given
    /// unless sized, that moves the window when dragged and maximizes it when double-clicked, as the
    /// native title bar does.</summary>
    public void TitleBarDragArea(int id, Box box = default)
    {
        _titleBarDragAreas.Add(id);
        Leaf(id, box with
        {
            Width = box.Width ?? Sizing.Grow(),
            Height = box.Height ?? Sizing.Grow(),
        });
    }

    public Scope CaptionButton(string id, CaptionButton button, Box box = default) => CaptionButton(GetId(id), button, box);

    /// <summary>
    /// One of the window's caption buttons, drawn by the app in its <see cref="TitleBar(int, Box)"/> in place of the
    /// platform's, which then draws none: what is recorded inside is what it shows. The platform takes it as its own, so
    /// it minimizes, maximizes or restores, or closes the window, and its maximize shows Snap Layouts, as the platform's
    /// do; the pointer over it is the platform's rather than the content's, so it says whether it is hovered or pressed
    /// with <see cref="IsCaptionButtonHovered"/> and <see cref="IsCaptionButtonPressed"/> rather than through input.
    /// Record each of the three, every frame, while <see cref="CanDrawTitleBar"/>.
    /// </summary>
    public Scope CaptionButton(int id, CaptionButton button, Box box = default)
    {
        _captionButtons.Add((button, id));
        return Row(id, box);
    }

    /// <summary>Whether the pointer is over <paramref name="button"/>, drawn by the app.</summary>
    public bool IsCaptionButtonHovered(CaptionButton button) => CaptionButtonState.Hovered == button;

    /// <summary>Whether the pointer holds <paramref name="button"/>, drawn by the app, down.</summary>
    public bool IsCaptionButtonPressed(CaptionButton button) => CaptionButtonState.Pressed == button;

    /// <summary>The window's icon, <paramref name="size"/> points square, drawn in the content as the
    /// app's own picture, such as in a title bar's menu or an About dialog. Records nothing while the
    /// window has no icon.</summary>
    public void AppIcon(float size, Box box = default)
    {
        if (WindowIcon == null)
            return;
        var imageId = ShowWindowIconImage(size);
        if (imageId == null)
            return;
        Image(imageId, size, size, box);
    }

    /// <summary>The id of the canvas image of the icon that suits <paramref name="size"/> points at its
    /// scale, each size the icon is drawn at keeping an image of its own; null where the canvas holds
    /// no images.</summary>
    private string? ShowWindowIconImage(float size)
    {
        var pixels = (int)MathF.Ceiling(size * _canvas.DpiScale);
        var image = WindowIcon!.PickImage(pixels);
        if (image == null)
            return null;
        var picked = image.Value;
        if (_windowIconImages.TryGetValue(picked.Width, out var shown) && shown.Image == picked)
            return shown.Id;
        var imageId = WindowIconImagePrefix + picked.Width;
        if (!SetImage(imageId, picked.Width, picked.Height, picked.Pixels))
            return null;
        _windowIconImages[picked.Width] = new ShownWindowIconImage(picked, imageId);
        return imageId;
    }

    /// <summary>An image of the window's icon the canvas holds, under <paramref name="Id"/>.</summary>
    private readonly record struct ShownWindowIconImage(WindowIconImage Image, string Id);

    /// <summary>Puts where this frame's <see cref="TitleBarDragArea(int, Box)"/>s were laid out into
    /// <paramref name="areas"/>, in UI points.</summary>
    internal void ListTitleBarDragAreas(List<UiRect> areas)
    {
        areas.Clear();
        foreach (var id in _titleBarDragAreas)
        {
            if (_rects.TryGetValue(id, out var rect))
                areas.Add(rect);
        }
    }

    /// <summary>Whether what the last frame drew topmost at <paramref name="point"/>, in UI points, is one of its title
    /// bar drag areas or caption buttons rather than something drawn over them. Asked between frames, as the platform
    /// hit-tests the window.</summary>
    internal bool IsTitleBarAreaOnTop(PointF point)
    {
        var top = TopmostAt(CollectionsMarshal.AsSpan(_hits), point, out _);
        if (top == 0)
            return false;
        if (_titleBarDragAreas.Contains(top))
            return true;
        foreach (var (_, id) in _captionButtons)
        {
            if (id == top)
                return true;
        }
        return false;
    }

    /// <summary>Puts where this frame's <see cref="CaptionButton(int, CaptionButton, Box)"/>s were laid out into
    /// <paramref name="buttons"/>, in UI points.</summary>
    internal void ListCaptionButtons(List<(CaptionButton Button, UiRect Rect)> buttons)
    {
        buttons.Clear();
        foreach (var (button, id) in _captionButtons)
        {
            if (_rects.TryGetValue(id, out var rect))
                buttons.Add((button, rect));
        }
    }

    private void BeginTitleBar()
    {
        TitleBarBackground = null;
        _titleBarDragAreas.Clear();
        _captionButtons.Clear();
    }
}
