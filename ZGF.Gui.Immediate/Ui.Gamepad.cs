using ZGF.Desktop;

namespace ZGF.Gui.Immediate;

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

    /// <summary>
    /// Gives the gamepad away for the next frame, as to a game reading the pad itself: its strokes, what it holds and
    /// the right stick are kept out of <see cref="Input"/> from the next frame for as long as this is called every
    /// frame, and come back the frame after the first one that does not call it. <see cref="UiInput.LastDevice"/>
    /// still follows the pad meanwhile, as the player is using it. Holding View for 0.75 s takes the pad back:
    /// <see cref="GamepadReclaimed"/> is true for that one frame, which sees the pad again, and calls to this are
    /// ignored until View is let go of, so a View still held does not give it away again at once.
    /// </summary>
    public void YieldGamepad()
    {
        if (!_reclaimHeld)
            _yieldAsked = true;
    }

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
    /// ended, as far as the stick leans, squared, over the time since.</summary>
    private void ScrollByGamepad()
    {
        var stick = _input.GamepadScroll;
        if (stick == default) return;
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
    /// focused stop, recorded under <paramref name="focusElement"/> (-1 for none), that can move that way, else the
    /// biggest of the topmost layer's outermost scrolls that can.</summary>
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
