using ZGF.Geometry;

namespace ZGF.Desktop;

/// <summary>A button of a window's caption, which an app may draw in its title bar in place of the
/// platform's own.</summary>
public enum CaptionButton
{
    Minimize,
    /// <summary>Maximizes the window, or restores a maximized one.</summary>
    Maximize,
    Close,
}

/// <summary>Where the app draws <paramref name="Button"/>, in window coordinates.</summary>
public readonly record struct CaptionButtonArea(CaptionButton Button, RectI Area);

/// <summary>Which of the caption buttons the app draws is under the pointer and which is held down by
/// it, as the platform tells them apart from the content's own input: none of either while the app
/// draws none.</summary>
public readonly record struct CaptionButtonState(CaptionButton? Hovered, CaptionButton? Pressed)
{
    public static CaptionButtonState None => default;
}
