using ZGF.Desktop;
using ZGF.Geometry;
using ZGF.KeyboardModule;

namespace ZGF.Gui.Immediate.Widgets;

/// <summary>What the pad's buttons do to a web page held by the pad alone, as a page drawn in an app's window with no
/// pointer (a payment form): given what the page has open.</summary>
public enum WebPadState
{
    /// <summary>Something that is not a text field has focus, or nothing has.</summary>
    Page,

    /// <summary>A text field has focus, in any frame (<see cref="WebPage.EditableFocus"/>).</summary>
    Field,

    /// <summary>A popup is open over the page, as a <c>&lt;select&gt;</c>'s list.</summary>
    Popup,
}

/// <summary>What one press of the pad does to the page.</summary>
public abstract record WebPadAction
{
    private WebPadAction() { }

    /// <summary>Keys sent to the page, as its own.</summary>
    public sealed record Keys(IReadOnlyList<KeyboardKey> Pressed, bool Shift) : WebPadAction;

    /// <summary>The on-screen keyboard is asked for, to type into the field focused.</summary>
    public sealed record OpenKeyboard : WebPadAction;
}

/// <summary>
/// The pad driving a web page through its own keyboard, so every frame of it, a cross-origin one included, is reached as
/// a keyboard user reaches it: the d-pad moves focus from one control to the next (Tab, Shift+Tab), or through an open
/// popup's items (the arrows); A presses what has focus (Space, which presses a button, ticks a box and opens a list), asks
/// for the keyboard on a text field, and picks a popup's item (Enter); B closes an open popup (Escape), and is otherwise left
/// to whatever holds the page; the right stick scrolls it.
/// </summary>
public static class WebPagePad
{
    /// <summary>What <paramref name="button"/> does in <paramref name="state"/>; null for a button this leaves alone.</summary>
    public static WebPadAction? Of(GamepadButton button, WebPadState state) => (button, state) switch
    {
        (GamepadButton.DpadUp, WebPadState.Popup) => Press(KeyboardKey.UpArrow),
        (GamepadButton.DpadDown, WebPadState.Popup) => Press(KeyboardKey.DownArrow),
        (GamepadButton.DpadLeft or GamepadButton.DpadRight, WebPadState.Popup) => null,
        (GamepadButton.DpadUp or GamepadButton.DpadLeft, _) => new WebPadAction.Keys([KeyboardKey.Tab], Shift: true),
        (GamepadButton.DpadDown or GamepadButton.DpadRight, _) => Press(KeyboardKey.Tab),
        (GamepadButton.A, WebPadState.Popup) => Press(KeyboardKey.Enter),
        (GamepadButton.A, WebPadState.Field) => new WebPadAction.OpenKeyboard(),
        (GamepadButton.A, WebPadState.Page) => Press(KeyboardKey.Space),
        (GamepadButton.B, WebPadState.Popup) => Press(KeyboardKey.Escape),
        _ => null,
    };

    /// <summary>What the page has open: a popup over all, else a text field focused, else the page.</summary>
    public static WebPadState StateOf(WebPage page) =>
        page.PopupShown ? WebPadState.Popup
        : page.EditableFocus is WebEditableFocus.Field ? WebPadState.Field
        : WebPadState.Page;

    private static readonly GamepadButton[] Buttons =
        [GamepadButton.DpadUp, GamepadButton.DpadDown, GamepadButton.DpadLeft, GamepadButton.DpadRight, GamepadButton.A, GamepadButton.B];

    /// <summary>Takes this frame's presses of the d-pad, A and B that do something to <paramref name="page"/> and does it,
    /// and scrolls it by the right stick at <paramref name="center"/>, in the page's points; true when A asked for the
    /// keyboard. Call it while the page is the topmost thing and the pad is the app's.</summary>
    public static bool Follow(this Ui ui, WebPage page, PointF center)
    {
        var input = ui.Input;
        var keyboard = false;
        foreach (var button in Buttons)
        {
            if (!input.IsGamepadPressed(button))
                continue;
            switch (Of(button, StateOf(page)))
            {
                case null:
                    continue;
                case WebPadAction.Keys keys:
                    input.TakeGamepad(button);
                    page.Press(keys.Pressed, keys.Shift);
                    break;
                case WebPadAction.OpenKeyboard:
                    input.TakeGamepad(button);
                    keyboard = true;
                    break;
                default:
                    throw new InvalidOperationException("Unknown pad action.");
            }
        }
        ui.ScrollByStick(page, center);
        return keyboard;
    }

    /// <summary>Scrolls <paramref name="page"/> at <paramref name="center"/>, in the page's points, by the right stick, as a
    /// wheel would, while what records it is the topmost layer; a page under a keyboard is scrolled by
    /// <see cref="UiWidgets.TypeIntoPage"/>.</summary>
    public static void ScrollByStick(this Ui ui, WebPage page, PointF center) => Scroll(ui, page, center, ui.Input.GamepadScroll);

    /// <summary>Scrolls <paramref name="page"/> at <paramref name="center"/> by <paramref name="scroll"/>, a stick's lean.</summary>
    internal static void Scroll(Ui ui, WebPage page, PointF center, PointF scroll)
    {
        if (scroll.X == 0f && scroll.Y == 0f)
            return;
        page.View.SendMouseWheel(center.X, center.Y, -scroll.X * StickWheel * ui.DeltaTime, -scroll.Y * StickWheel * ui.DeltaTime,
            WebInputModifiers.None);
        // An animation frame, as the scroll goes on while time passes: the next frame is then given the time since this one,
        // which a frame asked for otherwise is not, and a stick held still would scroll nothing.
        ui.RequestAnimationFrame();
    }

    /// <summary>How far the right stick at full tilt scrolls a page in a second, in wheel units (pixels).</summary>
    private const float StickWheel = 1400f;

    private static WebPadAction.Keys Press(KeyboardKey key) => new([key], Shift: false);
}
