using ZGF.Desktop;
using ZGF.Geometry;

namespace ZGF.Gui.Immediate;

/// <summary>
/// The pad as <see cref="Ui.YieldGamepad"/> gives it away for a frame, which the UI does not see: <paramref name="State"/>
/// as read, raw, with no dead zone; <paramref name="Held"/>, the buttons held as the UI would see them, the left stick's
/// directions as the d-pad and the triggers past halfway, each let go of a little below where it pressed, as the UI's
/// strokes are; and <paramref name="RightStick"/>, the right stick with its dead zone taken out, as
/// <see cref="UiInput.GamepadScroll"/> would be. <see cref="None"/>, the default, while nothing is given away.
/// </summary>
public readonly record struct GivenGamepad(GamepadState State, GamepadButtons Held, PointF RightStick)
{
    /// <summary>No pad given away: none is, this frame, or none is connected.</summary>
    public static GivenGamepad None => default;

    /// <summary>Whether a pad is given away this frame.</summary>
    public bool IsGiven => State.IsConnected;
}

public abstract partial class Ui
{
    /// <summary>How long View is held, while the pad is given away, to take it back.</summary>
    private const double ReclaimHoldSeconds = 0.75;

    /// <summary>How fast, in points a second, the right stick scrolls when pushed all the way; it scrolls by the
    /// square of how far it leans, so a light push moves slowly.</summary>
    private const float GamepadScrollSpeed = 1500f;

    /// <summary>Whether <see cref="YieldGamepad"/> was called during the frame being recorded.</summary>
    private bool _yieldAsked;

    /// <summary>Whether the pad was taken back and View is still held: no yield starts again until it is let go.</summary>
    private bool _reclaimHeld;

    /// <summary>When View went down while the pad was given away, by <see cref="RealTime"/>; NaN while it is up.</summary>
    private double _viewHeldSince = double.NaN;

    /// <summary>What the right stick scrolls along each axis: the scroll ids chosen when the last frame ended, 0 for
    /// none.</summary>
    private int _stickScrollX;
    private int _stickScrollY;

    /// <summary>The frame <see cref="StickScrollsOnlyAroundFocus"/> was last called in.</summary>
    private long _stickOnlyAroundFocusFrame = -1;

    /// <summary>Says that the right stick, from the next frame, scrolls only a scroll around the focused stop, never the
    /// biggest scroll of the topmost layer while focus has none around it, as a page whose fixed controls sit beside a
    /// pane scrolled only while focus is in it. Call it every frame it should hold, while recording.</summary>
    public void StickScrollsOnlyAroundFocus() => _stickOnlyAroundFocusFrame = _frame;

    /// <summary>
    /// Gives the gamepad away for the next frame, as to a game reading the pad itself: its strokes, what it holds and
    /// the right stick are kept out of <see cref="Input"/> from the next frame for as long as this is called every
    /// frame, and come back the frame after the first one that does not call it. <see cref="UiInput.LastDevice"/>
    /// still follows the pad meanwhile, as the player is using it. Holding View for 0.75 s takes the pad back:
    /// <see cref="GamepadReclaimed"/> is true for that one frame, which sees the pad again, and calls to this are
    /// ignored until View is let go of, so a View still held does not give it away again at once.
    /// </summary>
    /// <returns>The pad given away this frame, for what it is given to to read; <see cref="GivenGamepad.None"/> on a frame
    /// the UI still has it, as the first one asking, and the one taking it back.</returns>
    public GivenGamepad YieldGamepad()
    {
        if (!_reclaimHeld)
            _yieldAsked = true;
        return _input.GamepadWithheld ? _input.GamepadUnderneath : GivenGamepad.None;
    }

    /// <summary>Whether the frame last begun gave the pad away, so the host draws a frame whenever the pad changes at all,
    /// for what it is given to, rather than only when the UI would act on it.</summary>
    internal bool GamepadGivenAway => _input.GamepadWithheld;

    /// <summary>True for the one frame in which View, held 0.75 s while the pad was given away
    /// (<see cref="YieldGamepad"/>), took it back; the app decides what that does, such as moving focus out of
    /// the game.</summary>
    public bool GamepadReclaimed { get; private set; }

    /// <summary>Before anything reads <paramref name="input"/>: keeps the pad from it while it is given away, timing
    /// View held to take it back, and with nothing focused takes an A that brings focus in instead of activating.</summary>
    private void BeginGamepad(UiInput input)
    {
        GamepadReclaimed = false;
        var asked = _yieldAsked;
        _yieldAsked = false;
        var viewDown = input.IsGamepadDown(GamepadButton.View);
        if (_reclaimHeld && !viewDown)
            _reclaimHeld = false;
        if (asked && !_reclaimHeld)
            KeepGamepadFrom(input, viewDown);
        else
            _viewHeldSince = double.NaN;

        if (_focused == 0 && _hadTabStops && input.IsGamepadPressed(GamepadButton.A))
        {
            input.TakeGamepad(GamepadButton.A);
            _entryAsked = true;
        }
    }

    private void KeepGamepadFrom(UiInput input, bool viewDown)
    {
        if (viewDown)
        {
            if (double.IsNaN(_viewHeldSince))
                _viewHeldSince = RealTime;
            var held = RealTime - _viewHeldSince;
            if (held >= ReclaimHoldSeconds)
            {
                GamepadReclaimed = true;
                _reclaimHeld = true;
                _viewHeldSince = double.NaN;
                return;
            }
            // Nothing else may draw a frame while View is held, so ask for the one that takes the pad back.
            RequestUpdateIn(ReclaimHoldSeconds - held);
        }
        else
        {
            _viewHeldSince = double.NaN;
        }
        input.WithholdGamepad();
    }

    /// <summary>Scrolls by the right stick, before anything is recorded: the scrolls chosen when the last frame
    /// ended, as far as the stick leans, squared, over the time since. While it leans toward a scroll, it asks for
    /// the next frame as an animation: the host gives a frame no time while nothing animates, so the first frame
    /// it leans in from rest moves nothing, and without asking, every frame after would be given none either.</summary>
    private void ScrollByGamepad()
    {
        var stick = _input.GamepadScroll;
        if (stick == default) return;
        if ((stick.X != 0f && _stickScrollX != 0) || (stick.Y != 0f && _stickScrollY != 0))
            RequestAnimationFrame();
        var lean = MathF.Sqrt(stick.X * stick.X + stick.Y * stick.Y);
        var step = GamepadScrollSpeed * lean * DeltaTime;
        NudgeScroll(_stickScrollX, stick.X * step, x: true);
        NudgeScroll(_stickScrollY, stick.Y * step, x: false);
    }

    private void NudgeScroll(int id, float by, bool x)
    {
        if (id == 0 || by == 0f) return;
        var state = ScrollStateOf(id);
        if (state == null) return;
        if (x)
            state.OffsetX = Math.Clamp(state.OffsetX + by, 0f, MathF.Max(0f, state.MaxX));
        else
            state.OffsetY = Math.Clamp(state.OffsetY + by, 0f, MathF.Max(0f, state.MaxY));
    }

    /// <summary>Chooses what the right stick scrolls next frame along each axis: the innermost scroll around the
    /// focused stop, recorded under <paramref name="focusElement"/> (-1 for none), that can move that way, else, unless
    /// <see cref="StickScrollsOnlyAroundFocus"/> was asked this frame, the biggest of the topmost layer's outermost scrolls
    /// that can.</summary>
    private void AimGamepadScroll(int focusElement)
    {
        _stickScrollX = 0;
        _stickScrollY = 0;
        for (var index = focusElement; index >= 0 && (_stickScrollX == 0 || _stickScrollY == 0);)
        {
            ref var e = ref _tree[index];
            if (e.Layer != 0) break;
            var parent = e.Parent;
            var scroll = e.Id != 0 && _scrollIds.Contains(e.Id) ? ScrollStateOf(e.Id) : null;
            if (scroll != null)
            {
                if (_stickScrollX == 0 && scroll.ScrollsX && scroll.MaxX > 0f)
                    _stickScrollX = e.Id;
                if (_stickScrollY == 0 && scroll.ScrollsY && scroll.MaxY > 0f)
                    _stickScrollY = e.Id;
            }
            index = parent;
        }
        if (_stickOnlyAroundFocusFrame == _frame)
            return;
        if (_stickScrollX == 0)
            _stickScrollX = BiggestTopScroll(x: true);
        if (_stickScrollY == 0)
            _stickScrollY = BiggestTopScroll(x: false);
    }

    private int BiggestTopScroll(bool x)
    {
        var best = 0;
        var bestArea = -1f;
        foreach (var id in _topScrolls)
        {
            var scroll = ScrollStateOf(id);
            if (scroll == null) continue;
            if (x ? !scroll.ScrollsX || scroll.MaxX <= 0f : !scroll.ScrollsY || scroll.MaxY <= 0f) continue;
            var area = scroll.ViewportX * scroll.ViewportY;
            if (area <= bestArea) continue;
            best = id;
            bestArea = area;
        }
        return best;
    }
}
