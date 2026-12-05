using ZGF.Desktop;
using ZGF.Geometry;

namespace ZGF.Gui.Immediate;

public partial class Ui
{
    /// <summary>
    /// Whether a left drag scrolls what it is over, as a finger on a touchscreen does: off by default, as a mouse drags to
    /// select and move things; set it every frame where the pointer is most likely a finger (a touchscreen reaches the app
    /// as the mouse, and nothing tells the two apart). A press goes to what is under it as ever; once the pointer moves
    /// <see cref="DragScrollSlop"/> from where it went down, the innermost scroll under the press that moves along the
    /// drag's main axis follows the pointer, and what was pressed lets go without a click, nothing hovered meanwhile; let
    /// go of, it goes on at the pointer's speed, slowing to a stop (<see cref="ScrollFling"/>). What drags for itself, as a
    /// slider, keeps the pointer by <see cref="KeepPointerDrag"/>.
    /// </summary>
    public bool PointerDragScrolls { get; set; }

    /// <summary>How far, in points, the pointer moves with the button down before the drag scrolls: under it, a press is a
    /// press, as a finger always wobbles a little.</summary>
    public const float DragScrollSlop = 10f;

    /// <summary>How far back, in seconds, the pointer's speed is measured as a drag lets go.</summary>
    private const double FlingWindow = 0.1;

    /// <summary>What <see cref="_active"/> holds while a drag scrolls, so nothing else is held, hovered or clicked.</summary>
    private const int DragScrollActive = unchecked((int)0x8D5C_0001);

    private enum DragScrollPhase
    {
        None,

        /// <summary>The button went down over a scroll; not yet moved far enough to scroll.</summary>
        Pressed,

        /// <summary>The drag took a scroll, which follows the pointer.</summary>
        Dragging,
    }

    private DragScrollPhase _dragPhase;
    private PointF _dragPressedAt;

    /// <summary>The topmost scroll under the press, whose own or whose parents' axis the drag may take.</summary>
    private int _dragUnder;

    /// <summary>Whether what the press holds keeps the pointer for a drag of its own (<see cref="KeepPointerDrag"/>).</summary>
    private bool _dragKept;

    private int _dragScroll;
    private bool _dragX;
    private float _dragFromOffset;
    private float _dragFromPointer;

    /// <summary>Where this frame's drag puts the scroll it took, along its axis.</summary>
    private float _dragOffset;

    /// <summary>Whether a press this frame stops every fling where it is.</summary>
    private bool _flingsStopped;

    /// <summary>Whether the press stopped a fling under it, which is all it does: what it went down on is not pressed, as a
    /// tap stopping a list on a phone presses nothing in it.</summary>
    private bool _dragStoppedFling;

    private readonly List<(double Time, float At)> _dragSamples = new();

    /// <summary>Says the element with <paramref name="id"/>, while it holds the pointer, drags for itself, as a slider or a
    /// divider does, so the drag never scrolls what it is in (<see cref="PointerDragScrolls"/>). Call it every frame it is
    /// held; it does nothing for an element that does not hold the pointer.</summary>
    public void KeepPointerDrag(int id)
    {
        if (id != 0 && _active == id)
            _dragKept = true;
    }

    /// <summary>Whether a drag is scrolling now, which nothing else may take the pointer from.</summary>
    public bool DragScrolling => _dragPhase == DragScrollPhase.Dragging;

    /// <summary>Follows the pointer's drag as the frame begins, after the presses are tracked and before anything is
    /// recorded: a press over a scroll waits to see whether it moves past the slop; a drag past it takes the scroll and
    /// the pointer from what was pressed; a drag let go of flings.</summary>
    private void BeginDragScroll()
    {
        _flingsStopped = false;
        if (!PointerDragScrolls || _input.PointerLocked)
        {
            EndDragScroll(fling: false);
            return;
        }
        if (_input.WasPressed(PointerButton.Left))
        {
            EndDragScroll(fling: false);
            _flingsStopped = true;
            Topmost(_previousHits, null, out var topZ);
            var under = Topmost(_previousHits, _previousScrollIds, out var underZ);
            if (under == 0 || underZ < topZ)
                return;
            _dragPhase = DragScrollPhase.Pressed;
            _dragPressedAt = _input.Pointer;
            _dragUnder = under;
            _dragKept = false;
            _dragStoppedFling = Flinging(under);
            if (_dragStoppedFling)
                HoldForDrag();
            return;
        }
        switch (_dragPhase)
        {
            case DragScrollPhase.None:
                return;
            case DragScrollPhase.Pressed:
                if (!_input.IsDown(PointerButton.Left) || _dragKept)
                {
                    EndDragScroll(fling: false);
                    return;
                }
                if (_dragStoppedFling)
                    HoldForDrag();
                TakeDrag();
                return;
            case DragScrollPhase.Dragging:
                if (!_input.IsDown(PointerButton.Left))
                {
                    EndDragScroll(fling: true);
                    return;
                }
                FollowDrag();
                return;
            default:
                throw new InvalidOperationException($"Unknown drag phase {_dragPhase}.");
        }
    }

    /// <summary>Takes the scroll under the press once the pointer has moved past the slop, along the drag's main axis, or
    /// the other where nothing moves along that one.</summary>
    private void TakeDrag()
    {
        var pointer = _input.Pointer;
        var dx = pointer.X - _dragPressedAt.X;
        var dy = pointer.Y - _dragPressedAt.Y;
        if (dx * dx + dy * dy < DragScrollSlop * DragScrollSlop)
            return;
        var sideways = MathF.Abs(dx) > MathF.Abs(dy);
        var target = WheelTarget(_dragUnder, x: sideways);
        if (target == 0)
        {
            // Nothing under it moves that way: the press stays a press, as on a page that does not scroll.
            _dragPhase = DragScrollPhase.None;
            return;
        }
        if (!_states.TryGetValue(target, out var entry) || entry.State is not ScrollState state)
        {
            _dragPhase = DragScrollPhase.None;
            return;
        }
        _dragPhase = DragScrollPhase.Dragging;
        _dragScroll = target;
        _dragX = sideways;
        _dragFromOffset = sideways ? state.OffsetX : state.OffsetY;
        _dragFromPointer = sideways ? pointer.X : pointer.Y;
        _dragSamples.Clear();
        FollowDrag();
    }

    /// <summary>Puts the scroll taken where the pointer has taken it, one point for one, and keeps the pointer from
    /// everything else.</summary>
    private void FollowDrag()
    {
        var at = _dragX ? _input.Pointer.X : _input.Pointer.Y;
        _dragOffset = _dragFromOffset - (at - _dragFromPointer);
        _dragSamples.Add((Time, at));
        while (_dragSamples.Count > 2 && Time - _dragSamples[0].Time > FlingWindow)
            _dragSamples.RemoveAt(0);
        HoldForDrag();
    }

    /// <summary>Holds the pointer for the drag this frame, so nothing else is held, hovered, pressed or clicked.</summary>
    private void HoldForDrag()
    {
        _active = DragScrollActive;
        _activeSeen = true;
        _hovered = 0;
    }

    /// <summary>Whether <paramref name="id"/>, or a scroll it is in, is flinging.</summary>
    private bool Flinging(int id)
    {
        for (var depth = 0; id != 0 && depth < 64; depth++)
        {
            if (!_states.TryGetValue(id, out var entry) || entry.State is not ScrollState state)
                return false;
            if (state.FlingX.Moving || state.FlingY.Moving)
                return true;
            id = state.Parent;
        }
        return false;
    }

    /// <summary>Ends a drag, the pointer free again; let go of while scrolling and <paramref name="fling"/>, the scroll goes
    /// on at the speed the pointer had over its last moments.</summary>
    private void EndDragScroll(bool fling)
    {
        if (_active == DragScrollActive)
            _active = 0;
        _dragStoppedFling = false;
        if (_dragPhase == DragScrollPhase.Dragging)
        {
            if (fling && _states.TryGetValue(_dragScroll, out var entry) && entry.State is ScrollState state)
            {
                var axis = _dragX ? state.FlingX : state.FlingY;
                axis.Start(_dragX ? state.OffsetX : state.OffsetY, -PointerSpeed());
            }
        }
        _dragPhase = DragScrollPhase.None;
        _dragScroll = 0;
        _dragSamples.Clear();
    }

    /// <summary>How fast the pointer moved along the drag's axis over <see cref="FlingWindow"/> before now, in points a
    /// second; nothing where it stood still meanwhile.</summary>
    private float PointerSpeed()
    {
        var at = _dragX ? _input.Pointer.X : _input.Pointer.Y;
        var first = -1;
        for (var i = 0; i < _dragSamples.Count; i++)
        {
            if (Time - _dragSamples[i].Time <= FlingWindow + 1e-6)
            {
                first = i;
                break;
            }
        }
        if (first < 0)
            return 0f;
        var span = Time - _dragSamples[first].Time;
        if (span <= 1e-6)
            return 0f;
        return (float)((at - _dragSamples[first].At) / span);
    }

    /// <summary>Where the drag and any fling put the scroll <paramref name="id"/> this frame, as it is recorded.</summary>
    private void DragAndFling(int id, ScrollState state)
    {
        if (_flingsStopped)
        {
            state.FlingX.Stop();
            state.FlingY.Stop();
        }
        if (id == _wheelX)
            state.FlingX.Stop();
        if (id == _wheelY)
            state.FlingY.Stop();
        if (_dragPhase == DragScrollPhase.Dragging && id == _dragScroll)
        {
            var max = MathF.Max(0f, _dragX ? state.MaxX : state.MaxY);
            var placed = Math.Clamp(_dragOffset, 0f, max);
            // Held past an end, the content stays there, and coming back moves it at once, with no dead travel.
            _dragFromOffset += placed - _dragOffset;
            _dragOffset = placed;
            if (_dragX)
            {
                state.FlingX.Stop();
                state.OffsetX = placed;
            }
            else
            {
                state.FlingY.Stop();
                state.OffsetY = placed;
            }
            return;
        }
        state.OffsetX = state.FlingX.Step(this, state.OffsetX, state.MaxX);
        state.OffsetY = state.FlingY.Step(this, state.OffsetY, state.MaxY);
    }
}
