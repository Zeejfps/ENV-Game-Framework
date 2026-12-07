using ZGF.Desktop;
using ZGF.Fonts;
using ZGF.KeyboardModule;

namespace ZGF.Gui.Immediate.Widgets;

/// <summary>
/// The built-in widgets. Each is an extension method over the public <see cref="Ui"/> surface
/// only, so an app's own widgets are written exactly the same way.
/// </summary>
public static partial class UiWidgets
{
    private const float MinFieldWidth = 60f;
    private const int SliderKeySteps = 20;
    private const float SwitchInset = 2f;
    private const float SwitchAspect = 1.8f;

    /// <summary>A line of text; <paramref name="features"/> are the OpenType features it is shaped with, such as
    /// <see cref="FontFeatureSet.TabularFigures"/> for a number that changes in place.</summary>
    public static void Label(this Ui ui, string text, uint? color = null, float? size = null, bool bold = false, FontFeatureSet features = default) =>
        ui.Text(text, color: color, size: size, bold: bold, features: features);

    /// <summary>A title: <see cref="UiTheme.FontSizeTitle"/>, bold.</summary>
    public static void Heading(this Ui ui, string text) =>
        ui.Label(text, size: ui.Theme.FontSizeTitle, bold: true);

    /// <summary>A column filling the window on the theme's background, padded by its
    /// <see cref="UiTheme.ScreenPadding"/>.</summary>
    public static Ui.Scope Screen(this Ui ui)
    {
        var theme = ui.Theme;
        ui.WindowBackground = theme.Background;
        return ui.Column(new Box
        {
            Width = Sizing.Grow(),
            Height = Sizing.Grow(),
            Padding = theme.ScreenPadding,
            Background = theme.Background,
        });
    }

    /// <summary>A padded, bordered column on the theme's surface. Set the box's border width or
    /// radius to zero for a borderless or square one.</summary>
    public static Ui.Scope Panel(this Ui ui, Box box = default) => ui.Panel(0, box);

    /// <summary>A <see cref="Panel(Ui, Box)"/> hit-testable and measurable as <paramref name="id"/>.</summary>
    public static Ui.Scope Panel(this Ui ui, int id, Box box = default)
    {
        var theme = ui.Theme;
        return ui.Column(id, box with
        {
            Padding = box.Padding ?? theme.PanelPadding,
            Background = box.Background ?? theme.Surface,
            BorderColor = box.BorderColor ?? theme.Border,
            BorderWidth = box.BorderWidth ?? theme.BorderWidth,
            Radius = box.Radius ?? theme.PanelRadius,
        });
    }

    /// <summary>Pushes what follows to the end of the row or column, or leaves a fixed gap.</summary>
    public static void Spacer(this Ui ui, float? size = null)
    {
        var main = size is { } fixedSize ? Sizing.Fixed(fixedSize) : Sizing.Grow();
        ui.Leaf(ui.InRow ? new Box { Width = main, Height = 0f } : new Box { Width = 0f, Height = main });
    }

    /// <summary>A structural rule across the row or column, in <see cref="UiTheme.Separator"/>: all the
    /// way across, or <paramref name="length"/> long, as between a toolbar's groups of buttons.</summary>
    public static void Separator(this Ui ui, float? length = null)
    {
        var theme = ui.Theme;
        var across = length != null ? Sizing.Fixed(length.Value) : Sizing.Grow();
        ui.Leaf(ui.InRow
            ? new Box { Width = theme.SeparatorWidth, Height = across, Background = theme.Separator }
            : new Box { Width = across, Height = theme.SeparatorWidth, Background = theme.Separator });
    }

    /// <summary>Returns true on the frame the button is clicked, or activated with Enter or Space
    /// while it holds keyboard focus, which Tab gives it. The label doubles as the id unless
    /// <paramref name="id"/> is given. An <paramref name="icon"/> leads the label, in the label's
    /// color unless it has its own. While <paramref name="busy"/>, the work it started is under way: a
    /// <see cref="Spinner"/> leads the label in the icon's place, and the button keeps its colors but
    /// takes no input. It is drawn by the theme's <see cref="UiTheme.ButtonPainter"/>, or as
    /// <see cref="PaintButton"/> draws one.</summary>
    public static bool Button(this Ui ui, string label, Sizing? width = null, bool enabled = true, string? id = null,
        ButtonVariant variant = ButtonVariant.Neutral, UiIcon? icon = null, bool busy = false)
    {
        var state = ui.ButtonBehavior(id ?? label, enabled, busy);
        var face = new ButtonFace(label, variant, icon, width);
        var painter = ui.Theme.ButtonPainter;
        if (painter != null)
            painter(ui, state, face);
        else
            ui.PaintButton(state, face);
        ui.Semantics(state.Id, SemanticRole.Button, label, ButtonStates(state.Availability));
        return state.Activated;
    }

    private static SemanticStates ButtonStates(ButtonAvailability availability) => availability switch
    {
        ButtonAvailability.Enabled => SemanticStates.None,
        ButtonAvailability.Disabled => SemanticStates.Disabled,
        ButtonAvailability.Busy => SemanticStates.Busy,
        _ => throw new ArgumentOutOfRangeException(nameof(availability), availability, null),
    };

    /// <summary>What a button does, without drawing it: under the pointer it shows the hand cursor,
    /// it is a Tab stop, and Enter or Space activates it while it holds focus; it takes no input
    /// unless <paramref name="enabled"/> and not <paramref name="busy"/>. Record its element with the
    /// returned <see cref="ButtonState.Id"/> this frame, so it is hit-testable on the next.</summary>
    public static ButtonState ButtonBehavior(this Ui ui, int id, bool enabled = true, bool busy = false)
    {
        var i = Pressable(ui, id, enabled && !busy, out var keyed, out var ring);
        var availability = busy ? ButtonAvailability.Busy : enabled ? ButtonAvailability.Enabled : ButtonAvailability.Disabled;
        return new ButtonState(i.Id, availability, i.Hovered, i.Held || keyed, ring, i.Clicked || keyed);
    }

    public static ButtonState ButtonBehavior(this Ui ui, string id, bool enabled = true, bool busy = false) =>
        ui.ButtonBehavior(ui.GetId(id), enabled, busy);

    /// <summary>The stock look of a <see cref="Button"/>: <see cref="UiTheme.ControlHeight"/> tall on
    /// its variant's colors, a <see cref="Spinner"/> leading the label while busy — for a painter of an
    /// app's own to fall back to.</summary>
    public static void PaintButton(this Ui ui, in ButtonState state, in ButtonFace face)
    {
        var theme = ui.Theme;
        var (fill, border, text) = ButtonColors(theme, face.Variant, state);

        using (ui.Row(state.Id, new Box
        {
            Width = face.Width ?? Sizing.Fit(),
            Height = theme.ControlHeight,
            Padding = new Spacing(theme.ControlPaddingX, 0f),
            Gap = theme.GapTight,
            AlignX = Align.Center,
            AlignY = Align.Center,
            Background = fill,
            BorderColor = border,
            BorderWidth = border != 0 ? theme.BorderWidth : 0f,
            Radius = theme.CornerRadius,
        }))
        {
            if (state.Availability == ButtonAvailability.Busy)
                ui.Spinner(fill, color: text);
            else if (face.Icon != null)
                ui.Icon(IconIn(face.Icon.Value, text, state.Availability == ButtonAvailability.Enabled));
            ui.Text(face.Label, color: text, overflow: face.Width != null ? TextOverflow.Ellipsis : TextOverflow.Clip);
            if (state.FocusVisible) FocusRing(ui, theme.CornerRadius);
        }
    }

    private static UiIcon IconIn(UiIcon icon, uint text, bool enabled) =>
        icon.Color != 0 && enabled ? icon : icon with { Color = text };

    /// <summary>Returns true on the frame <paramref name="value"/> changes, by a click or by Space
    /// while focused. Ids work as for <see cref="Button"/>. When not <paramref name="enabled"/> it
    /// shows <paramref name="value"/> greyed out and ignores input. Given a <paramref name="width"/>,
    /// a label too long for it ends in an ellipsis. A <paramref name="bold"/> label stands out, e.g.
    /// as a choice changed from its default. A <paramref name="compact"/> one is a list row tall, the
    /// theme's <see cref="UiTheme.RowHeight"/>, rather than a control: for lists and stacks of options.</summary>
    public static bool Checkbox(this Ui ui, string label, ref bool value, uint? textColor = null, string? id = null, bool enabled = true,
        Sizing? width = null, bool bold = false, bool compact = false)
    {
        if (!DrawCheckbox(ui, label, null, 0u, value, !value, textColor, id, enabled, width, bold, compact)) return false;
        value = !value;
        return true;
    }

    /// <summary>A two-state checkbox as <see cref="Checkbox(Ui, string, ref bool, uint?, string?, bool, Sizing?, bool, bool)"/>,
    /// labelled with <paramref name="label"/>'s runs in their own styles, its marked runs on
    /// <paramref name="markBackground"/>; their color and weight are the caller's, so a disabled one is
    /// greyed by them. Pass the same list while the label is the same, as <see cref="Ui.RichText"/> keeps
    /// its layout by the list.</summary>
    public static bool Checkbox(this Ui ui, IReadOnlyList<RichTextRun> label, uint markBackground, ref bool value, string id, bool enabled = true,
        Sizing? width = null, bool compact = false)
    {
        if (!DrawCheckbox(ui, id, label, markBackground, value, !value, null, id, enabled, width, false, compact)) return false;
        value = !value;
        return true;
    }

    /// <summary>A checkbox for a group of choices: <paramref name="value"/> is null when only some
    /// are on, shown as a filled square. A click turns it on unless it is already, then off; returns
    /// true on that frame. Otherwise as the two-state <see cref="Checkbox(Ui, string, ref bool, uint?, string?, bool, Sizing?, bool)"/>.</summary>
    public static bool Checkbox(this Ui ui, string label, ref bool? value, uint? textColor = null, string? id = null, bool enabled = true,
        Sizing? width = null, bool bold = false, bool compact = false)
    {
        if (!DrawCheckbox(ui, label, null, 0u, value, value != true, textColor, id, enabled, width, bold, compact)) return false;
        value = value != true;
        return true;
    }

    /// <summary>A checkbox for a group of choices as <see cref="Checkbox(Ui, string, ref bool?, uint?, string?, bool, Sizing?, bool, bool)"/>,
    /// labelled with <paramref name="label"/>'s runs as the two-state
    /// <see cref="Checkbox(Ui, IReadOnlyList{RichTextRun}, uint, ref bool, string, bool, Sizing?, bool)"/> is.</summary>
    public static bool Checkbox(this Ui ui, IReadOnlyList<RichTextRun> label, uint markBackground, ref bool? value, string id, bool enabled = true,
        Sizing? width = null, bool compact = false)
    {
        if (!DrawCheckbox(ui, id, label, markBackground, value, value != true, null, id, enabled, width, false, compact)) return false;
        value = value != true;
        return true;
    }

    /// <summary>Draws a checkbox showing <paramref name="value"/>, which becomes <paramref name="clicked"/> on the
    /// frame it returns true.</summary>
    private static bool DrawCheckbox(Ui ui, string label, IReadOnlyList<RichTextRun>? runs, uint markBackground, bool? value, bool clicked,
        uint? textColor, string? id, bool enabled, Sizing? width, bool bold, bool compact)
    {
        var theme = ui.Theme;
        var i = Pressable(ui, id ?? label, enabled, out var activated, out var ring);
        var on = value == true;
        var mixed = value is null;
        var height = compact ? theme.RowHeight : theme.ControlHeight;
        if (ui.WantsSemantics)
            DescribeCheckbox(ui, i.Id, runs != null ? string.Concat(runs.Select(run => run.Text)) : label,
                i.Clicked || activated ? clicked : value, enabled);

        using (ui.Row(i.Id, new Box { Width = width ?? Sizing.Fit(), Height = height, Gap = theme.Gap }))
        {
            var size = theme.CheckboxSize;
            var accent = !enabled ? theme.TextDisabled : i.Hovered ? theme.AccentHovered : theme.Accent;
            using (ui.Box(new Box
            {
                Width = size,
                Height = size,
                AlignX = mixed ? Align.Center : default,
                AlignY = mixed ? Align.Center : default,
                Background = on ? accent : theme.Field,
                BorderColor = on ? 0u : i.Hovered ? theme.BorderStrong : theme.Border,
                BorderWidth = on ? 0f : theme.BorderWidth,
                Radius = theme.RadiusSmall,
            }))
            {
                if (on)
                    ui.PaintGlyph(UiGlyph.Checkmark, theme.OnAccent);
                else if (mixed)
                    ui.Leaf(new Box { Width = size / 2f, Height = size / 2f, Background = accent, Radius = theme.RadiusSmall / 2f });
                if (ring) FocusRing(ui, theme.RadiusSmall);
            }
            if (runs != null)
            {
                using (ui.Box(new Box { Width = width != null ? Sizing.Grow() : Sizing.Fit(), Height = Sizing.Grow(), AlignY = Align.Center, Clip = true }))
                    ui.RichText(runs, wrap: false, markBackground: markBackground);
            }
            else
                ui.Text(label, color: !enabled ? theme.TextDisabled : textColor ?? theme.Text, bold: bold,
                    overflow: width != null ? TextOverflow.Ellipsis : TextOverflow.Clip);
        }
        return i.Clicked || activated;
    }

    /// <summary>An on/off switch for a setting that takes effect at once: a pill whose knob sits at
    /// the right, on the accent, while <paramref name="value"/> is on. A click, or Space or Enter while
    /// focused, flips it and returns true on that frame. It has no label of its own; the row it sits
    /// in names it.</summary>
    public static bool Switch(this Ui ui, string id, ref bool value, bool enabled = true)
    {
        if (!DrawSwitch(ui, id, value, enabled)) return false;
        value = !value;
        return true;
    }

    private static void DescribeCheckbox(Ui ui, int id, string label, bool? value, bool enabled)
    {
        var states = value switch
        {
            true => SemanticStates.Checked,
            false => SemanticStates.None,
            null => SemanticStates.Mixed,
        };
        ui.Semantics(id, SemanticRole.Checkbox, label, states | (enabled ? SemanticStates.None : SemanticStates.Disabled));
    }

    private static bool DrawSwitch(Ui ui, string id, bool on, bool enabled)
    {
        var theme = ui.Theme;
        var i = Pressable(ui, id, enabled, out var activated, out var ring);
        var knob = theme.CheckboxSize;
        var height = knob + SwitchInset * 2;
        var accent = !enabled ? theme.TextDisabled : i.Hovered ? theme.AccentHovered : theme.Accent;
        var off = i.Hovered && enabled ? theme.ControlHovered : theme.Control;
        var onAfter = i.Clicked || activated ? !on : on;
        ui.Semantics(i.Id, SemanticRole.Switch, null,
            (onAfter ? SemanticStates.Checked : SemanticStates.None) | (enabled ? SemanticStates.None : SemanticStates.Disabled));
        using (ui.Row(i.Id, new Box
        {
            Width = MathF.Round(height * SwitchAspect),
            Height = height,
            Padding = SwitchInset,
            AlignX = on ? Align.End : Align.Start,
            AlignY = Align.Center,
            Background = on ? accent : off,
            BorderColor = on ? 0u : theme.Border,
            BorderWidth = on ? 0f : theme.BorderWidth,
            Radius = height / 2f,
        }))
        {
            var knobColor = !enabled ? theme.TextDisabled : on ? theme.OnAccent : theme.TextMuted;
            ui.Leaf(new Box { Width = knob, Height = knob, Background = knobColor, Radius = knob / 2f });
            if (ring) FocusRing(ui, height / 2f);
        }
        return i.Clicked || activated;
    }

    /// <summary>Returns true on frames where <paramref name="value"/> changes: by dragging, or by
    /// Left/Right (a twentieth of the range), Home and End while focused.</summary>
    public static bool Slider(this Ui ui, string id, ref float value, float min, float max, Sizing? width = null)
    {
        var theme = ui.Theme;
        var i = ui.Interact(id);
        if (i.Hovered || i.Held) ui.SetCursor(MouseCursor.Hand);
        var focused = ui.TabStop(i.Id);
        var radius = theme.SliderThumbSize / 2;

        var before = value;
        ui.KeepPointerDrag(i.Id);
        if (i.Held && max > min && ui.TryGetRect(i.Id, out var rect))
        {
            var track = MathF.Max(1f, rect.Width - radius * 2);
            var t = Math.Clamp((ui.Input.Pointer.X - rect.X - radius) / track, 0f, 1f);
            value = min + t * (max - min);
        }
        else if (focused && max > min)
        {
            value = SliderKeys(ui, value, min, max);
        }

        var fraction = max > min ? Math.Clamp((value - min) / (max - min), 0f, 1f) : 0f;
        if (ui.WantsSemantics)
            ui.Semantics(i.Id, SemanticRole.Slider, value: value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
        var ring = focused && ui.FocusVisible;
        var trackHeight = theme.SliderTrackHeight;
        using (ui.Row(i.Id, new Box
        {
            Width = width ?? Sizing.Grow(MinFieldWidth),
            Height = theme.ControlHeight,
            Padding = new Spacing(radius, 0f),
        }))
        using (ui.Box(new Box { Width = Sizing.Grow(), Height = trackHeight, Background = theme.Control, Radius = trackHeight / 2 }))
        {
            ui.Leaf(new Box { Width = Sizing.Percent(fraction), Height = Sizing.Grow(), Background = theme.Accent, Radius = trackHeight / 2 });
            using (ui.Float(fraction, 0.5f, -radius, -radius, new Box
            {
                Width = theme.SliderThumbSize,
                Height = theme.SliderThumbSize,
                Background = theme.OnAccent,
                BorderColor = ring ? theme.FocusRing : i.Held || i.Hovered ? theme.Accent : theme.BorderStrong,
                BorderWidth = ring ? theme.FocusRingWidth : theme.BorderWidth,
                Radius = radius,
            }, z: 1)) { }
        }
        return value != before;
    }

    public static void ProgressBar(this Ui ui, float fraction, Sizing? width = null)
    {
        var theme = ui.Theme;
        var height = theme.ProgressHeight;
        using (ui.Box(new Box { Width = width ?? Sizing.Grow(), Height = height, Background = theme.Control, Radius = height / 2 }))
        {
            if (ui.WantsSemantics)
                ui.Semantics(SemanticRole.ProgressBar, value: Math.Clamp(fraction, 0f, 1f).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            ui.Leaf(new Box { Width = Sizing.Percent(Math.Clamp(fraction, 0f, 1f)), Height = Sizing.Grow(), Background = theme.Accent, Radius = height / 2 });
        }
    }

    /// <summary>Paints <see cref="UiTheme.FocusRing"/> on the element being recorded, rounded by
    /// <paramref name="radius"/>, without changing its layout — for a widget of an app's own that
    /// holds focus while <see cref="Ui.FocusVisible"/>: inside its edge, or, where the theme sets a
    /// <see cref="UiTheme.FocusRingGap"/>, that far outside it over a band of <see cref="UiTheme.FocusRingGapColor"/>,
    /// drawn over its content and outside its own clip.</summary>
    public static void FocusRing(this Ui ui, float radius)
    {
        var theme = ui.Theme;
        if (theme.FocusRingGap > 0f)
        {
            ui.PaintOver((theme.FocusRing, theme.FocusRingWidth, theme.FocusRingGap, theme.FocusRingGapColor, radius), static (p, s) =>
            {
                var gap = OutsetRect(p.Rect, s.FocusRingGap);
                p.FillRect(gap, 0u, s.radius + s.FocusRingGap, s.FocusRingGapColor, s.FocusRingGap);
                var reach = s.FocusRingGap + s.FocusRingWidth;
                p.FillRect(OutsetRect(p.Rect, reach), 0u, s.radius + reach, s.FocusRing, s.FocusRingWidth);
            });
            return;
        }
        ui.Paint((theme.FocusRing, theme.FocusRingWidth, theme.FocusRingInset, radius), static (p, s) =>
        {
            var r = p.Rect;
            var inset = s.FocusRingInset;
            p.FillRect(new UiRect(r.X + inset, r.Y + inset, r.Width - inset * 2, r.Height - inset * 2), 0u, MathF.Max(0f, s.radius - inset),
                s.FocusRing, s.FocusRingWidth);
        });
    }

    /// <summary><paramref name="rect"/> grown by <paramref name="by"/> on every side.</summary>
    private static UiRect OutsetRect(UiRect rect, float by) => new(rect.X - by, rect.Y - by, rect.Width + by * 2f, rect.Height + by * 2f);

    /// <summary>An <see cref="Ui.Interact(int)"/> that shows the hand cursor while the pointer is
    /// over it: a click target that takes no keyboard focus.</summary>
    public static Interaction Clickable(this Ui ui, int id)
    {
        var i = ui.Interact(id);
        if (i.Hovered) ui.SetCursor(MouseCursor.Hand);
        return i;
    }

    public static Interaction Clickable(this Ui ui, string id) => ui.Clickable(ui.GetId(id));

    /// <summary>The behavior every built-in button shares: a <see cref="Clickable(Ui, int)"/>, without
    /// the hand cursor unless <paramref name="hand"/>, that is a Tab stop unless not
    /// <paramref name="tabStop"/>: <paramref name="activated"/> by Enter, Space or a gamepad's A while focused, and
    /// to draw a <see cref="FocusRing"/> while <paramref name="ring"/>. Inert when not
    /// <paramref name="enabled"/>.</summary>
    public static Interaction Pressable(this Ui ui, int id, bool enabled, out bool activated, out bool ring, bool hand = true,
        bool tabStop = true)
    {
        activated = false;
        ring = false;
        if (!enabled) return Interaction.Inert(id);
        var i = ui.Interact(id);
        if (hand && i.Hovered) ui.SetCursor(MouseCursor.Hand);
        if (!tabStop) return i;
        var focused = ui.TabStop(i.Id);
        if (focused)
            ui.Hint(UsualHint.Activate);
        activated = focused && ui.Input.TakeActivate();
        ring = focused && ui.FocusVisible;
        return i;
    }

    public static Interaction Pressable(this Ui ui, string id, bool enabled, out bool activated, out bool ring) =>
        ui.Pressable(ui.GetId(id), enabled, out activated, out ring);

    private static (uint Fill, uint Border, uint Text) ButtonColors(UiTheme theme, ButtonVariant variant, in ButtonState state) =>
        ButtonColors(theme, variant, state.Availability != ButtonAvailability.Disabled, state.Down, state.Hovered);

    private static (uint Fill, uint Border, uint Text) ButtonColors(UiTheme theme, ButtonVariant variant, bool enabled, bool pressed, bool hovered)
    {
        if (!enabled)
            return variant == ButtonVariant.Ghost ? (0u, 0u, theme.TextDisabled) : (theme.Control, 0u, theme.TextDisabled);
        return variant switch
        {
            ButtonVariant.Primary => (pressed ? theme.AccentPressed : hovered ? theme.AccentHovered : theme.Accent, 0u, theme.OnAccent),
            ButtonVariant.Ghost => (theme.ControlFill(pressed, hovered), 0u, theme.Text),
            ButtonVariant.Danger => (pressed ? UiColor.Mix(theme.Danger, theme.Background, 0.15f) : hovered ? UiColor.Mix(theme.Danger, theme.Text, 0.1f) : theme.Danger,
                0u, theme.OnDanger),
            _ => (theme.ControlFill(pressed, hovered, theme.Control), theme.Border, theme.Text),
        };
    }

    /// <summary>The fill of a control: <see cref="UiTheme.ControlPressed"/> while pressed,
    /// <see cref="UiTheme.ControlHovered"/> under the pointer, otherwise <paramref name="rest"/> — none,
    /// for a ghost control.</summary>
    public static uint ControlFill(this UiTheme theme, bool pressed, bool hovered, uint rest = 0u)
    {
        if (pressed) return theme.ControlPressed;
        if (hovered) return theme.ControlHovered;
        return rest;
    }

    /// <summary><paramref name="box"/> on the raised surface of a popup — its border, radius and
    /// shadow — wherever it leaves those unset.</summary>
    public static Box PopupSurface(this UiTheme theme, Box box) => box with
    {
        Background = box.Background ?? theme.SurfaceRaised,
        BorderColor = box.BorderColor ?? theme.Border,
        BorderWidth = box.BorderWidth ?? theme.BorderWidth,
        Radius = box.Radius ?? theme.PopupRadius,
        Shadow = box.Shadow ?? theme.PopupShadow,
    };

    private static float SliderKeys(Ui ui, float value, float min, float max)
    {
        var step = (max - min) / SliderKeySteps;
        foreach (var stroke in ui.Input.Keys)
        {
            if ((stroke.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Super)) != 0) continue;
            value = stroke.Key switch
            {
                KeyboardKey.LeftArrow or KeyboardKey.DownArrow => Math.Max(min, value - step),
                KeyboardKey.RightArrow or KeyboardKey.UpArrow => Math.Min(max, value + step),
                KeyboardKey.Home => min,
                KeyboardKey.End => max,
                _ => value,
            };
        }
        return value;
    }
}
