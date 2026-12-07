using ZGF.Desktop;
using ZGF.Geometry;
using ZGF.KeyboardModule;
using ZGF.Svg;

namespace ZGF.Gui.Immediate.Widgets;

public static partial class UiWidgets
{
    private const float MinWindowWidth = 320f;
    private const float MinWindowHeight = 240f;
    private const float ResizeGripSize = 16f;
    private const float ResizeGripStep = 4f;

    internal static int DialogCardId(int dialogId) => HashCode.Combine(dialogId, "card");

    /// <summary>How long a dialog takes to come in: its backdrop fading in as its card fades in, rising and
    /// growing into place.</summary>
    public const float DialogInSeconds = 0.18f;

    /// <summary>How long a dialog takes to go once it closes: its backdrop fading out as its card fades out,
    /// sinking and shrinking.</summary>
    public const float DialogOutSeconds = 0.14f;

    /// <summary>How far below its place a dialog's card is drawn as it comes in or goes.</summary>
    private const float DialogMoveBy = 8f;

    /// <summary>How much smaller than its size a dialog's card is drawn as it comes in or goes.</summary>
    private const float DialogShrinkBy = 0.03f;

    /// <summary>When, in <see cref="Ui.Time"/>, a dialog last opened, last showed open, and last closed.</summary>
    private sealed class DialogShown
    {
        public double OpenedAt = double.NegativeInfinity;
        public bool Open;
        public double SeenOpenAt = double.NegativeInfinity;
        public double ClosedAt = double.NegativeInfinity;
    }

    /// <summary>The id of the close button of the dialog, tab or window with <paramref name="ownerId"/>.</summary>
    internal static int CloseButtonId(int ownerId) => HashCode.Combine(ownerId, "close");

    /// <summary>
    /// A modal dialog while <paramref name="open"/>: a titled card centered over the window on a
    /// dimmed backdrop that takes every pointer, wheel and key event from what is behind it. What is
    /// recorded inside is its body, which scrolls when the card would not fit the window. Escape or a
    /// gamepad's B, the close button or a press on the backdrop set <paramref name="open"/> to false; keyboard focus
    /// returns to where it was once the dialog is gone. A dialog recorded while another is open
    /// stacks on top of it. The close button is a Tab stop; a dialog whose
    /// <see cref="DialogActions"/> offer a way out leaves it off with <paramref name="closeButton"/>.
    /// A dialog that gives Escape a use of its own for a while, such as cancelling an edit, turns
    /// <paramref name="closeOnEscape"/> off meanwhile.
    /// <paramref name="box"/> sizes and pads the card (the theme's <see cref="UiTheme.DialogWidth"/>
    /// wide by default). Record the content only while <see cref="Ui.Scope.IsOpen"/>; dispose either way.
    /// It comes in over <see cref="DialogInSeconds"/>: the backdrop fades in, and the card fades in as it rises and
    /// grows into place; it takes input from the first frame. Recorded on after it closes, it goes over
    /// <see cref="DialogOutSeconds"/> the same way back, its content still recorded while <see cref="Ui.Scope.IsOpen"/>
    /// but taking no input, the keys and focus already back with what is behind it.
    /// </summary>
    public static Ui.Scope Dialog(this Ui ui, string id, string title, ref bool open, Box box = default, bool closeButton = true,
        bool closeOnEscape = true)
    {
        var theme = ui.Theme;
        var dialogId = ui.GetId(id);
        closeButton &= theme.DialogCloseButton;
        if (!open)
            return Going(ui, dialogId, title, box, closeButton);
        var arrived = Arrival(ui, dialogId);
        var dialog = ui.Modal(dialogId, new Box
        {
            Background = WithAlpha(theme.Scrim, arrived),
            AlignX = Align.Center,
            AlignY = Align.Center,
            Padding = theme.DialogMargin,
        });

        var backdrop = ui.Interact(dialogId);
        if (closeOnEscape)
            ui.Hint(UsualHint.Cancel);
        var escaped = closeOnEscape && ui.Input.TakeCancel();
        var dismissed = escaped || backdrop.Pressed;

        Card(ui, dialogId, box, arrived);
        if (DialogHeader(ui, dialogId, title, closeButton, back: null, out _))
            dismissed = true;
        if (dismissed)
            Dismiss(ui, ref open);

        ui.Scroll(HashCode.Combine(dialogId, "body"), new Box { Height = Sizing.Grow(), Gap = theme.Gap, Padding = BodyPadding(theme) });
        return dialog;
    }

    /// <summary>The card of a dialog, drawn as much as <paramref name="shown"/> says: faded, below its place and
    /// smaller by what is left of 1.</summary>
    private static void Card(Ui ui, int dialogId, Box box, float shown)
    {
        var theme = ui.Theme;
        ui.Column(DialogCardId(dialogId), box with
        {
            Width = box.Width ?? theme.DialogWidth,
            Height = box.Height ?? Sizing.Fit(0f, MathF.Max(0f, ui.Height - theme.DialogMargin * 2)),
            Padding = box.Padding ?? theme.DialogPadding,
            Gap = box.Gap ?? theme.DialogGap,
            Background = box.Background ?? theme.SurfaceRaised,
            BorderColor = box.BorderColor ?? theme.Border,
            BorderWidth = box.BorderWidth ?? theme.BorderWidth,
            Radius = box.Radius ?? theme.DialogRadius,
            Shadow = box.Shadow ?? theme.DialogShadow,
            Opacity = (box.Opacity ?? 1f) * shown,
            Transform = shown < 1f
                ? new UiTransform(offsetY: DialogMoveBy * (1f - shown), scale: 1f - DialogShrinkBy * (1f - shown))
                : box.Transform,
        });
    }

    /// <summary>How far, eased, the dialog with <paramref name="dialogId"/> has come in since it opened, from 0 to 1.</summary>
    private static float Arrival(Ui ui, int dialogId)
    {
        var shown = ui.GetState<DialogShown>(HashCode.Combine(dialogId, "shown"));
        if (ui.OpenedThisFrame(dialogId))
            shown.OpenedAt = ui.Time;
        shown.Open = true;
        shown.SeenOpenAt = ui.Time;
        var progress = (float)Math.Clamp((ui.Time - shown.OpenedAt) / DialogInSeconds, 0, 1);
        if (progress < 1f)
            ui.RequestAnimationFrame();
        return Ease.OutCubic(progress);
    }

    /// <summary>
    /// A dialog that has closed, going over <see cref="DialogOutSeconds"/> from the frame it was first recorded
    /// closed, if it showed open just before; nothing once it has gone, or for one that was not open. It is drawn
    /// over an <see cref="Ui.Overlay"/>, so nothing in it takes the pointer and the keys and focus are back with
    /// what is behind it already.
    /// </summary>
    private static Ui.Scope Going(Ui ui, int dialogId, string title, Box box, bool closeButton)
    {
        var shown = ui.GetState<DialogShown>(HashCode.Combine(dialogId, "shown"));
        if (shown.Open)
        {
            shown.Open = false;
            shown.ClosedAt = ui.Time - shown.SeenOpenAt <= DialogOutSeconds ? ui.Time : double.NegativeInfinity;
        }
        var gone = (float)Math.Clamp((ui.Time - shown.ClosedAt) / DialogOutSeconds, 0, 1);
        if (gone >= 1f)
            return default;
        ui.RequestAnimationFrame();
        var left = 1f - Ease.OutCubic(gone);
        var theme = ui.Theme;
        var dialog = ui.Overlay(new Box
        {
            Background = WithAlpha(theme.Scrim, left),
            AlignX = Align.Center,
            AlignY = Align.Center,
            Padding = theme.DialogMargin,
        });
        Card(ui, dialogId, box, left);
        DialogHeader(ui, dialogId, title, closeButton, back: null, out _);
        ui.Scroll(HashCode.Combine(dialogId, "body"), new Box { Height = Sizing.Grow(), Gap = theme.Gap, Padding = BodyPadding(theme) });
        return dialog;
    }

    /// <summary><paramref name="color"/> with its alpha scaled by <paramref name="amount"/>.</summary>
    private static uint WithAlpha(uint color, float amount)
    {
        var alpha = (uint)MathF.Round((color >> 24) * Math.Clamp(amount, 0f, 1f));
        return alpha << 24 | color & 0x00FFFFFFu;
    }

    /// <summary>
    /// A <see cref="Dialog"/> in a window of its own while <paramref name="open"/>, so its size does
    /// not depend on the main window's: <paramref name="width"/> by <paramref name="height"/> points
    /// when it opens, or where <paramref name="bounds"/> says it was left, which it keeps up to date
    /// for the app to save. The window has no frame of the platform's: the dialog draws its title and
    /// its close button, moves the window when dragged by its background anywhere but its controls, and a grip in its bottom-right corner that
    /// sizes it, down to <paramref name="minWidth"/> by <paramref name="minHeight"/> points, a smallest
    /// size the content then scrolls in. The main window is dimmed and takes no
    /// input until it closes, and a press on it keeps the dialog. The close button sets
    /// <paramref name="open"/> to false, and so do Escape and a gamepad's B unless not <paramref name="closeOnEscape"/>,
    /// which leaves them to the content — to step back from a page of the dialog. Where the platform
    /// has no windows to give, it is a <see cref="Dialog"/> card over the main window instead. Record the content only while
    /// <see cref="Ui.Scope.IsOpen"/>; dispose either way.
    /// </summary>
    public static Ui.Scope WindowDialog(this Ui ui, string id, string title, ref bool open, float width, float height, ref WindowBounds? bounds,
        bool closeOnEscape = true, float minWidth = MinWindowWidth, float minHeight = MinWindowHeight) =>
        WindowDialog(ui, id, title, ref open, width, height, ref bounds, back: null, out _, closeOnEscape, minWidth, minHeight);

    /// <summary>
    /// A <see cref="WindowDialog(Ui, string, string, ref bool, float, float, ref WindowBounds?, bool, float, float)"/> whose
    /// title is led, while <paramref name="back"/> is given, by an arrow pointing back, named <paramref name="back"/> for its
    /// tooltip and for assistive tech, to step back from a page of the dialog to the one before it, as a browser's back does;
    /// <paramref name="backPressed"/> is whether it was pressed this frame. Nothing else steps back: Escape still closes the
    /// dialog where <paramref name="closeOnEscape"/>, as the close button does.
    /// </summary>
    public static Ui.Scope WindowDialog(this Ui ui, string id, string title, ref bool open, float width, float height, ref WindowBounds? bounds,
        string? back, out bool backPressed, bool closeOnEscape = true, float minWidth = MinWindowWidth, float minHeight = MinWindowHeight)
    {
        backPressed = false;
        if (!open) return default;

        var theme = ui.Theme;
        var dialogId = ui.GetId(id);
        var dialog = ui.Modal(dialogId, new Box { Background = theme.Scrim });
        if (closeOnEscape)
            ui.Hint(UsualHint.Cancel);
        var dismissed = closeOnEscape && ui.Input.TakeCancel();

        var windowId = DialogCardId(dialogId);
        ui.Window(windowId, title, ref open, width, height, ref bounds, out var native);
        var content = native ? WindowFrameBox(theme) : WindowCardBox(theme);
        ui.Column(content);
        var handle = ui.InteractBackground(HashCode.Combine(dialogId, "drag"), windowId);
        if (DialogHeader(ui, dialogId, title, closeButton: true, back, out backPressed))
            dismissed = true;
        if (native)
        {
            DragWindow(ui, windowId, handle);
            ResizeGrip(ui, dialogId, windowId, minWidth, minHeight);
        }
        if (dismissed)
            Dismiss(ui, ref open);

        ui.Scroll(HashCode.Combine(dialogId, "body"), new Box { Height = Sizing.Grow(), Gap = theme.Gap, Padding = BodyPadding(theme) });
        return dialog;
    }

    /// <summary>Moves the window by as far as the pointer has moved since <paramref name="handle"/>
    /// was pressed.</summary>
    private static void DragWindow(Ui ui, int windowId, Interaction handle)
    {
        if (!ui.TryGetRect(windowId, out var rect)) return;
        if (!ui.TryGetDragStart(handle, new PointF(rect.X, rect.Y), out var start)) return;

        var pointer = ui.Input.Pointer;
        var press = ui.PressPosition;
        var x = start.X + pointer.X - press.X;
        var y = start.Y + pointer.Y - press.Y;
        if (x == rect.X && y == rect.Y) return;
        ui.PlaceWindow(windowId, rect with { X = x, Y = y });
    }

    /// <summary>A grip in the bottom-right corner that sizes the window by as far as the pointer has
    /// moved since it was pressed, no smaller than <paramref name="minWidth"/> by <paramref name="minHeight"/>.</summary>
    private static void ResizeGrip(Ui ui, int dialogId, int windowId, float minWidth, float minHeight)
    {
        var theme = ui.Theme;
        var grip = ui.Interact(HashCode.Combine(dialogId, "resize"));
        if (grip.Hovered || grip.Held)
            ui.SetCursor(MouseCursor.ResizeNwse);
        var inset = -(ResizeGripSize + theme.BorderWidth + ResizeGripStep / 2);
        using (ui.Float(1f, 1f, inset, inset, new Box { Width = ResizeGripSize, Height = ResizeGripSize }, id: grip.Id))
            ui.Paint(theme.TextMuted, PaintResizeGrip);
        ResizeWindow(ui, windowId, grip, minWidth, minHeight);
    }

    /// <summary>Three short diagonals stepping into the corner.</summary>
    private static void PaintResizeGrip(UiPainter p, uint color)
    {
        var r = p.Rect;
        for (var step = 1; step <= 3; step++)
        {
            var reach = step * ResizeGripStep;
            p.Line(new PointF(r.Right - reach, r.Bottom), new PointF(r.Right, r.Bottom - reach), 1f, color);
        }
    }

    private static void ResizeWindow(Ui ui, int windowId, Interaction grip, float minWidth, float minHeight)
    {
        if (!ui.TryGetRect(windowId, out var rect)) return;
        if (!ui.TryGetDragStart(grip, rect, out var start)) return;

        var pointer = ui.Input.Pointer;
        var press = ui.PressPosition;
        var width = MathF.Round(MathF.Max(minWidth, start.Width + pointer.X - press.X));
        var height = MathF.Round(MathF.Max(minHeight, start.Height + pointer.Y - press.Y));
        if (width == rect.Width && height == rect.Height) return;
        ui.PlaceWindow(windowId, rect with { Width = width, Height = height });
    }

    /// <summary>A dialog filling a window of its own: no shadow, which the window would cut off.</summary>
    private static Box WindowFrameBox(UiTheme theme) => new()
    {
        Height = Sizing.Grow(),
        Padding = theme.DialogPadding,
        Gap = theme.DialogGap,
        Background = theme.SurfaceRaised,
        BorderColor = theme.Border,
        BorderWidth = theme.BorderWidth,
        Radius = theme.DialogRadius,
    };

    private static Box WindowCardBox(UiTheme theme) => WindowFrameBox(theme) with
    {
        Shadow = theme.DialogShadow,
    };

    /// <summary>The arrow leading a dialog's title while it can step back.</summary>
    private static readonly IconGlyph BackArrow = IconGlyph.FromSvg(SvgDocument.Parse(
        """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M19 12H5M12 19l-7-7 7-7"/></svg>"""));

    /// <summary>The id of the back arrow of the dialog with <paramref name="dialogId"/>.</summary>
    internal static string BackButtonId(int dialogId) => "dialog-back-" + dialogId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The arrow back, drawn as the close button is, a square of <paramref name="size"/> filled only while hovered or
    /// held, the arrow lighting with it; <paramref name="shown"/> of the way in, fading and sliding in from the left, and
    /// pressable only while <paramref name="live"/>, as it is not while it goes. Whether it was pressed.</summary>
    private static bool BackButton(Ui ui, string id, string name, float size, float shown, bool live)
    {
        var theme = ui.Theme;
        var state = live ? ui.CloseButtonBehavior(ui.GetId(id)) : default;
        if (live)
        {
            ui.Semantics(state.Id, SemanticRole.Button, name);
            ui.Tooltip(state.Id, name);
        }
        using (ui.Box(state.Id, new Box
        {
            Width = size,
            Height = size,
            AlignX = Align.Center,
            AlignY = Align.Center,
            Radius = theme.CornerRadius,
            Background = theme.ControlFill(state.Down, state.Hovered),
            Opacity = shown < 1f ? shown : null,
            Transform = shown < 1f ? new UiTransform(offsetX: -HeaderSlide * (1f - shown)) : null,
        }))
        {
            ui.Glyph(BackArrow, CloseGlyphColor(theme, state.Hovered || state.FocusVisible, hideIdle: false), theme.IconSize,
                new Box { Width = Sizing.Fit(theme.IconSize), Height = theme.IconSize });
            if (state.FocusVisible) FocusRing(ui, theme.CornerRadius);
        }
        return state.Activated;
    }

    /// <summary>How long a dialog's header takes to turn: a new title fading in as it slides the last of
    /// <see cref="HeaderSlide"/> into place while the old one fades out the other way, and the arrow back coming in or
    /// going, the title sliding over to make room for it or to take its place.</summary>
    public const float HeaderTurnSeconds = 0.22f;

    private const float HeaderSlide = 10f;

    /// <summary>What a dialog's header showed, and when it last turned, so it turns rather than jumps.</summary>
    private sealed class HeaderShown
    {
        public bool Seen;
        public string Title = "";
        public string? Before;
        public double TitleAt = double.NegativeInfinity;

        /// <summary>The arrow's name, kept while it goes.</summary>
        public string? Back;

        public bool BackOn;
        public double BackAt = double.NegativeInfinity;
    }

    /// <summary>How far, eased, a turn begun at <paramref name="at"/> has gone, keeping frames coming until it has.</summary>
    private static float HeaderTurn(Ui ui, double at)
    {
        var progress = (float)Math.Clamp((ui.Time - at) / HeaderTurnSeconds, 0, 1);
        if (progress < 1f)
            ui.RequestAnimationFrame();
        return Ease.OutCubic(progress);
    }

    /// <summary>The dialog's title, led by an arrow back named <paramref name="back"/> where one is given, and its close
    /// button, over a separator. Returns whether the close button was clicked; <paramref name="backPressed"/>, whether the
    /// arrow was.</summary>
    private static bool DialogHeader(Ui ui, int dialogId, string title, bool closeButton, string? back, out bool backPressed)
    {
        var theme = ui.Theme;
        var closeSize = theme.IconButtonSize;
        var clicked = false;
        backPressed = false;
        // A title or an arrow changed turns the header; as the dialog opens it shows what it shows at once.
        var shown = ui.GetState<HeaderShown>(HashCode.Combine(dialogId, "header"));
        if (!shown.Seen || ui.OpenedThisFrame(dialogId))
        {
            (shown.Seen, shown.Title, shown.Before, shown.TitleAt) = (true, title, null, double.NegativeInfinity);
            (shown.Back, shown.BackOn, shown.BackAt) = (back, back != null, double.NegativeInfinity);
        }
        if (shown.Title != title)
            (shown.Before, shown.Title, shown.TitleAt) = (shown.Title, title, ui.Time);
        if (shown.BackOn != (back != null))
            (shown.BackOn, shown.BackAt) = (back != null, ui.Time);
        if (back != null)
            shown.Back = back;
        var turned = HeaderTurn(ui, shown.TitleAt);
        var arrowIn = shown.BackOn ? HeaderTurn(ui, shown.BackAt) : 1f - HeaderTurn(ui, shown.BackAt);
        var arrowName = arrowIn > 0f ? shown.Back : null;
        var arrow = arrowName != null;
        // With the arrow, the title stands in the middle of the row beside it, a little nearer it than the gap a row keeps.
        var row = !arrow
            ? new Box { Height = closeButton ? closeSize : Sizing.Fit(), Gap = theme.Gap }
            : new Box { Height = closeSize, Gap = theme.Gap / 2f, AlignY = Align.Center };
        using (ui.Row(row))
        {
            if (arrowName != null)
                backPressed = BackButton(ui, BackButtonId(dialogId), arrowName, closeSize, arrowIn, live: back != null);
            // The title is laid out beside the arrow, drawn back where it stood without one by as much as the arrow is not yet in.
            var makingRoom = arrow ? -(closeSize + theme.Gap / 2f) * (1f - arrowIn) : 0f;
            using (ui.Row(new Box { Width = Sizing.Grow() }))
            {
                ui.Text(title, Look(turned, makingRoom + HeaderSlide * (1f - turned)), size: theme.FontSizeTitle, bold: true,
                    overflow: TextOverflow.Ellipsis);
                // The title it turns from, over where the new one stands, fading out as it slides the other way.
                if (turned < 1f && shown.Before != null)
                {
                    using (ui.Float(0f, 0f, box: Look(1f - turned, makingRoom - HeaderSlide * turned)))
                        ui.Text(shown.Before, size: theme.FontSizeTitle, bold: true, overflow: TextOverflow.Ellipsis);
                }
            }
            if (closeButton && ui.CloseButton(CloseButtonId(dialogId), closeSize))
                clicked = true;
        }
        ui.Leaf(new Box { Width = Sizing.Grow(), Height = theme.SeparatorWidth, Background = theme.Separator });
        return clicked;
    }

    /// <summary>A box drawn <paramref name="opacity"/> opaque and <paramref name="offsetX"/> points along, as a header's title
    /// is while it turns; plain once it has.</summary>
    private static Box Look(float opacity, float offsetX) => new()
    {
        Opacity = opacity < 1f ? opacity : null,
        Transform = offsetX != 0f ? new UiTransform(offsetX: offsetX) : null,
    };

    /// <summary>The room a dialog's body keeps inside its scroll: none, or where the theme rings focus outside a widget, the
    /// ring's reach, so the ring of a button at the body's edge, as its actions are, shows whole rather than cut by the scroll.</summary>
    private static Spacing BodyPadding(UiTheme theme) =>
        theme.FocusRingGap > 0f ? new Spacing(theme.FocusRingReach) : default;

    private static void Dismiss(Ui ui, ref bool open)
    {
        open = false;
        ui.RequestUpdate();
    }

    /// <summary>The row of a dialog's buttons, last in its body: aligned to the end, set apart from
    /// the content above by the theme's <see cref="UiTheme.DialogGap"/>.</summary>
    public static Ui.Scope DialogActions(this Ui ui)
    {
        var theme = ui.Theme;
        return ui.Row(new Box
        {
            Width = Sizing.Grow(),
            Padding = new Spacing(0f, theme.DialogGap - theme.Gap, 0f, 0f),
            Gap = theme.Gap,
            AlignX = Align.End,
            AlignY = Align.Center,
        });
    }
}
