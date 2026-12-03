using ZGF.Geometry;

namespace ZGF.Desktop;

/// <summary>What the app draws in a title bar its content reaches under: the title bar's color, which
/// the platform shows behind its caption buttons, the areas, in window coordinates, that move the
/// window when dragged and maximize it when double-clicked, and the caption buttons the app draws
/// itself, which the platform then takes as its own in place of drawing them: none to have the
/// platform draw them. <paramref name="Reaches"/> says whether a point, in window coordinates, shows the
/// drag area or button there rather than something the app draws over it, such as a panel sliding over
/// the title bar, which then takes the pointer as the rest of the content does.</summary>
public sealed record TitleBarContent(
    uint Background,
    IReadOnlyList<RectI> DragAreas,
    IReadOnlyList<CaptionButtonArea> Buttons,
    Func<PointI, bool> Reaches);
