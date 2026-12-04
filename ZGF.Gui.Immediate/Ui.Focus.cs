using ZGF.Desktop;

namespace ZGF.Gui.Immediate;

/// <summary>A way focus moves across the screen, as a gamepad's d-pad moves it.</summary>
public enum FocusDirection
{
    Up,
    Down,
    Left,
    Right,
}

public abstract partial class Ui
{
    /// <summary>The room, in points, focus scrolling leaves between the focused element and the edge of a scroll it
    /// is brought into, where the scroll is big enough for it: 20 unless set, more where a focus ring stands outside what
    /// has focus or the scroll's edge fades out. Kept across frames.</summary>
    public float FocusScrollMargin { get; set; } = 20f;

    /// <summary>A stop recorded this frame: its id, whether it takes text, the element open when it was recorded,
    /// whose ancestors are what clip and scroll it, and the innermost <see cref="FocusGroup(int)"/> it is in, or 0.</summary>
    private readonly record struct TabStopEntry(int Id, FocusText Text, int Element, int Group);

    /// <summary>Whether what holds focus takes the keyboard's keys and text.</summary>
    private enum FocusText : byte
    {
        None,

        /// <summary>It takes them, so app shortcuts stand down.</summary>
        Keys,

        /// <summary>A text field: it takes them except while <see cref="PadEntersText"/>, when it is a stop that opens
        /// entry, so shortcuts read from the pad, with what was used last, at once, before the field is drawn.</summary>
        KeysUnlessPadEnters,
    }

    private static FocusText TextOf(bool takesText, bool padEnters) =>
        !takesText ? FocusText.None : padEnters ? FocusText.KeysUnlessPadEnters : FocusText.Keys;

    /// <summary>The stop last focused in a <see cref="FocusGroup(int)"/>, 0 for none yet, and the frame the group
    /// was last recorded in, for dropping it once unused.</summary>
    private readonly record struct FocusGroupMemory(int Stop, long Seen);

    /// <summary>A move of focus asked for by <see cref="MoveFocus(int)"/> or <see cref="MoveFocus(FocusDirection)"/>,
    /// made once the layers have settled.</summary>
    private abstract record FocusMove
    {
        private FocusMove()
        {
        }

        public static readonly FocusMove Forward = new Step(1);
        public static readonly FocusMove Back = new Step(-1);
        private static readonly FocusMove Up = new Toward(FocusDirection.Up);
        private static readonly FocusMove Down = new Toward(FocusDirection.Down);
        private static readonly FocusMove Left = new Toward(FocusDirection.Left);
        private static readonly FocusMove Right = new Toward(FocusDirection.Right);

        public static FocusMove TowardOf(FocusDirection direction) => direction switch
        {
            FocusDirection.Up => Up,
            FocusDirection.Down => Down,
            FocusDirection.Left => Left,
            FocusDirection.Right => Right,
            _ => throw new ArgumentOutOfRangeException(nameof(direction), direction, "Not a focus direction."),
        };

        /// <summary>To the next stop in Tab order, or the previous one when <see cref="By"/> is negative.</summary>
        public sealed record Step(int By) : FocusMove;

        /// <summary>To the nearest stop in <see cref="Direction"/>.</summary>
        public sealed record Toward(FocusDirection Direction) : FocusMove;

        /// <summary>Into <see cref="FocusGroup(int)"/> <see cref="Group"/>: to the stop it remembers, when
        /// <see cref="Remembered"/> and that stop can be reached, else to the first of its stops that shows.</summary>
        public sealed record Into(int Group, bool Remembered) : FocusMove;

        /// <summary>Onto the stop <see cref="Stop"/>, scrolled into view.</summary>
        public sealed record Onto(int Stop) : FocusMove;
    }

    private readonly Stack<int> _focusGroups = new();
    private readonly Dictionary<int, FocusGroupMemory> _focusGroupMemory = new();

    /// <summary>The group each <see cref="FocusGroup(int)"/> was last recorded in, 0 for none: a stop is in every group
    /// around its own, which each remember it, though entering by direction looks only at the innermost.</summary>
    private readonly Dictionary<int, int> _focusGroupParent = new();
    private FocusMove? _deferredMove;
    private long _deferredMoveFrame;

    /// <summary>Whether a gamepad's A asked, with nothing focused, for the first stop that shows: taken from the
    /// input when the frame began, so nothing activates on it, and answered once the frame is recorded.</summary>
    private bool _entryAsked;

    /// <summary>Whether the last frame recorded any stop, so an A pressed with nothing focused has one to bring
    /// focus to.</summary>
    private bool _hadTabStops;

    /// <summary>
    /// A scope whose <see cref="TabStop"/>s are one group, such as a row of cards: focus moved into it by direction
    /// from outside it lands on the stop last focused in it, while that is still recorded, rather than on the
    /// nearest, so going up and down past rows keeps each row's place. Only the innermost group a stop is recorded
    /// in counts. What a group remembers is dropped once it goes unrecorded for about a thousand frames.
    /// </summary>
    public Scope FocusGroup(int id)
    {
        _focusGroupMemory[id] = _focusGroupMemory.TryGetValue(id, out var memory)
            ? memory with { Seen = _frame }
            : new FocusGroupMemory(0, _frame);
        _focusGroupParent[id] = _focusGroups.Count > 0 ? _focusGroups.Peek() : 0;
        _focusGroups.Push(id);
        return BeginScope(ScopeKind.FocusGroup);
    }

    /// <inheritdoc cref="FocusGroup(int)"/>
    public Scope FocusGroup(string id) => FocusGroup(GetId(id));

    /// <summary>Says that the scroll with <paramref name="scrollId"/> brings focus into view itself, as a row of cards
    /// paging a page at a time does: a move of focus by direction or Tab then scrolls the scrolls around it, but not
    /// this one. Call it every frame it should hold, while recording.</summary>
    public void ScrollsToFocusItself(int scrollId) => GetState<ScrollState>(scrollId).FocusPlacedFrame = _frame;

    /// <summary>Moves focus into the <see cref="FocusGroup(int)"/> with <paramref name="groupId"/>, showing it, at the
    /// time <see cref="MoveFocus(FocusDirection)"/> would move it: to the stop the group remembers, among those in it or
    /// in a group inside it, when <paramref name="remembered"/> and that stop is still recorded and can be reached; else
    /// to the first of its stops shown whole in the window, or failing that the first shown at all, as after paging a
    /// scroll. With none, focus stays where it is.</summary>
    public void FocusInto(int groupId, bool remembered = true)
    {
        _deferredMove = new FocusMove.Into(groupId, remembered);
        _deferredMoveFrame = _frame;
        RequestUpdate();
    }

    /// <inheritdoc cref="FocusInto(int, bool)"/>
    public void FocusInto(string groupId, bool remembered = true) => FocusInto(GetId(groupId), remembered);

    /// <summary>Moves focus onto the stop with <paramref name="id"/>, showing it, at the time <see cref="MoveFocus(FocusDirection)"/>
    /// would move it, and scrolls every scroll around it to show it whole, as a move by direction does, which
    /// <see cref="Focus"/> does not: for a stop that may be out of sight, as the option chosen in a row of them on a page
    /// opened scrolled. A stop not recorded by then leaves focus where it is.</summary>
    public void FocusOnto(int id)
    {
        _deferredMove = new FocusMove.Onto(id);
        _deferredMoveFrame = _frame;
        RequestUpdate();
    }

    /// <summary>Where the stop holding focus was laid out, as <see cref="TryGetRect"/> tells it; false while nothing holds
    /// focus or it has not been laid out, as on the frame it is first recorded.</summary>
    public bool TryGetFocusRect(out UiRect rect)
    {
        rect = default;
        return _focused != 0 && TryGetRect(_focused, out rect);
    }

    /// <summary>Whether what is being recorded is in the topmost <see cref="Layer"/>, so it takes keys and the
    /// gamepad: false under a dialog, a menu or anything else open over it.</summary>
    public bool InTopLayer => _block == InputBlock.None;

    private void Make(FocusMove move)
    {
        switch (move)
        {
            case FocusMove.Step step:
                StepFocus(step.By);
                break;
            case FocusMove.Toward toward:
                FocusToward(toward.Direction);
                break;
            case FocusMove.Into into:
                FocusIntoGroup(into.Group, into.Remembered);
                break;
            case FocusMove.Onto onto:
                var at = IndexOfStop(onto.Stop);
                if (at >= 0)
                    FocusStop(at);
                break;
            default:
                throw new InvalidOperationException($"Unknown focus move {move}.");
        }
    }

    /// <summary>Moves focus for this frame's gamepad: an A that asked for it brings focus in, and each d-pad stroke
    /// nothing took moves it that way, taking the stroke when it does. Whether focus moved.</summary>
    private bool TraverseByGamepad()
    {
        var entry = _entryAsked;
        _entryAsked = false;
        if (_tabStops.Count == 0) return false;
        var moved = entry && _focused == 0 && EnterFocus();
        var strokes = _input.Gamepad;
        var i = 0;
        while (i < strokes.Count)
        {
            var direction = DirectionOf(strokes[i].Button);
            if (direction != null && FocusToward(direction.Value))
            {
                _input.TakeGamepadAt(i);
                moved = true;
            }
            else
            {
                i++;
            }
        }
        return moved;
    }

    private static FocusDirection? DirectionOf(GamepadButton button) => button switch
    {
        GamepadButton.DpadUp => FocusDirection.Up,
        GamepadButton.DpadDown => FocusDirection.Down,
        GamepadButton.DpadLeft => FocusDirection.Left,
        GamepadButton.DpadRight => FocusDirection.Right,
        _ => null,
    };

    /// <summary>Focuses the first stop recorded that shows in the window. Whether there was one.</summary>
    private bool EnterFocus()
    {
        for (var i = 0; i < _tabStops.Count; i++)
        {
            var stop = _tabStops[i];
            if (!_rects.TryGetValue(stop.Id, out var rect)) continue;
            if (!Reachable(stop.Element, rect, throughScrolls: false)) continue;
            FocusStop(i);
            return true;
        }
        return false;
    }

    /// <summary>Moves focus to the nearest stop in <paramref name="direction"/> from the focused element, as laid out
    /// this frame, or with nothing focused to the first stop that shows. Candidates lie past the focused element's
    /// centre that way; those overlapping it across the direction come before any that do not, then the nearest
    /// by the gap along the direction plus twice the offset of their centres across it, the first recorded on a
    /// tie. Entering a <see cref="FocusGroup(int)"/> lands on the stop it remembers. Whether focus moved.</summary>
    private bool FocusToward(FocusDirection direction)
    {
        if (_focused == 0) return EnterFocus();
        if (!_rects.TryGetValue(_focused, out var fromRect)) return false;
        var from = Project(fromRect, direction);
        var best = -1;
        var bestInBeam = false;
        var bestScore = float.PositiveInfinity;
        for (var i = 0; i < _tabStops.Count; i++)
        {
            var stop = _tabStops[i];
            if (stop.Id == _focused) continue;
            if (!_rects.TryGetValue(stop.Id, out var rect)) continue;
            var to = Project(rect, direction);
            if (to.Middle <= from.Middle) continue;
            var inBeam = to.CrossStart < from.CrossEnd && to.CrossEnd > from.CrossStart;
            if (best >= 0 && bestInBeam && !inBeam) continue;
            var score = MathF.Max(0f, to.Start - from.End) + 2f * MathF.Abs(to.CrossMiddle - from.CrossMiddle);
            if (best >= 0 && inBeam == bestInBeam && score >= bestScore) continue;
            if (!Reachable(stop.Element, rect, throughScrolls: true)) continue;
            best = i;
            bestInBeam = inBeam;
            bestScore = score;
        }
        if (best < 0) return false;
        FocusStop(RememberedIn(_tabStops[best].Group, GroupOfStop(_focused), best));
        return true;
    }

    /// <summary>Focuses a stop in <paramref name="group"/> as <see cref="FocusInto(int, bool)"/> says. Whether there was one.</summary>
    private bool FocusIntoGroup(int group, bool remembered)
    {
        if (remembered && _focusGroupMemory.TryGetValue(group, out var memory) && memory.Stop != 0)
        {
            var at = IndexOfStop(memory.Stop);
            if (at >= 0 && InGroup(_tabStops[at].Group, group) && _rects.TryGetValue(memory.Stop, out var rect)
                && Reachable(_tabStops[at].Element, rect, throughScrolls: true))
            {
                FocusStop(at);
                return true;
            }
        }
        var partly = -1;
        for (var i = 0; i < _tabStops.Count; i++)
        {
            var stop = _tabStops[i];
            if (!InGroup(stop.Group, group) || !_rects.TryGetValue(stop.Id, out var rect)) continue;
            if (!Shown(stop.Element, rect, throughScrolls: false, out var shown)) continue;
            if (shown == rect)
            {
                FocusStop(i);
                return true;
            }
            if (partly < 0)
                partly = i;
        }
        if (partly < 0) return false;
        FocusStop(partly);
        return true;
    }

    /// <summary>Whether a stop whose innermost group is <paramref name="inner"/> is in <paramref name="group"/>: that
    /// group, or one inside it.</summary>
    private bool InGroup(int inner, int group)
    {
        // A group recorded inside itself would loop; no nesting is ever this deep.
        for (var depth = 0; inner != 0 && depth < 64; depth++)
        {
            if (inner == group) return true;
            if (!_focusGroupParent.TryGetValue(inner, out inner)) return false;
        }
        return false;
    }

    /// <summary>The stop to land on for <paramref name="nearest"/>, in <paramref name="group"/>, coming from
    /// <paramref name="fromGroup"/>: the stop the group remembers when coming from outside it and that stop is
    /// recorded and can be reached, else <paramref name="nearest"/>.</summary>
    private int RememberedIn(int group, int fromGroup, int nearest)
    {
        if (group == 0 || group == fromGroup) return nearest;
        if (!_focusGroupMemory.TryGetValue(group, out var memory) || memory.Stop == 0) return nearest;
        for (var i = 0; i < _tabStops.Count; i++)
        {
            var stop = _tabStops[i];
            if (stop.Id != memory.Stop || stop.Group != group) continue;
            if (!_rects.TryGetValue(stop.Id, out var rect) || !Reachable(stop.Element, rect, throughScrolls: true)) return nearest;
            return i;
        }
        return nearest;
    }

    /// <summary>A rect seen along <paramref name="direction"/>: its extent along it, growing that way, and across it.</summary>
    private readonly record struct Projected(float Start, float End, float CrossStart, float CrossEnd)
    {
        public float Middle => (Start + End) / 2f;
        public float CrossMiddle => (CrossStart + CrossEnd) / 2f;
    }

    private static Projected Project(UiRect rect, FocusDirection direction) => direction switch
    {
        FocusDirection.Right => new Projected(rect.X, rect.Right, rect.Y, rect.Bottom),
        FocusDirection.Left => new Projected(-rect.Right, -rect.X, rect.Y, rect.Bottom),
        FocusDirection.Down => new Projected(rect.Y, rect.Bottom, rect.X, rect.Right),
        FocusDirection.Up => new Projected(-rect.Bottom, -rect.Y, rect.X, rect.Right),
        _ => throw new ArgumentOutOfRangeException(nameof(direction), direction, "Not a focus direction."),
    };

    /// <summary>Whether <paramref name="rect"/>, recorded under <paramref name="element"/>, shows in the window this
    /// frame, or with <paramref name="throughScrolls"/> would once the scrolls around it brought it in: no element
    /// that clips without scrolling cuts it away, nor the window. A stop in a popup is taken to show, as the popup is
    /// placed where it does.</summary>
    private bool Reachable(int element, UiRect rect, bool throughScrolls) => Shown(element, rect, throughScrolls, out _);

    /// <summary>As <see cref="Reachable"/>, with what of <paramref name="rect"/> shows in <paramref name="shown"/>.</summary>
    private bool Shown(int element, UiRect rect, bool throughScrolls, out UiRect shown)
    {
        shown = rect;
        for (var index = element; index >= 0;)
        {
            ref var e = ref _tree[index];
            if (e.Layer != 0) return true;
            if (e.Clip)
            {
                var clip = new UiRect(e.X, e.Y, e.W, e.H);
                var scroll = throughScrolls && _scrollIds.Contains(e.Id) ? ScrollStateOf(e.Id) : null;
                if (scroll != null)
                {
                    shown = new UiRect(
                        scroll.ScrollsX ? clip.X : shown.X,
                        scroll.ScrollsY ? clip.Y : shown.Y,
                        scroll.ScrollsX ? clip.Width : shown.Width,
                        scroll.ScrollsY ? clip.Height : shown.Height);
                }
                if (!shown.Intersects(clip)) return false;
                shown = shown.Intersect(clip);
            }
            // A float that does not keep its parent's clip is cut by nothing around it but the window.
            if (e.Floating && !e.KeepsClip) break;
            index = e.Parent;
        }
        var window = new UiRect(0f, 0f, Width, Height);
        if (!shown.Intersects(window)) return false;
        shown = shown.Intersect(window);
        return true;
    }

    private ScrollState? ScrollStateOf(int id) =>
        _states.TryGetValue(id, out var entry) && entry.State is ScrollState state ? state : null;

    private int IndexOfStop(int id)
    {
        if (id == 0) return -1;
        for (var i = 0; i < _tabStops.Count; i++)
        {
            if (_tabStops[i].Id == id)
                return i;
        }
        return -1;
    }

    private int GroupOfStop(int id)
    {
        var at = IndexOfStop(id);
        return at < 0 ? 0 : _tabStops[at].Group;
    }

    /// <summary>Focuses the stop at <paramref name="index"/>, showing focus, and scrolls it into view.</summary>
    private void FocusStop(int index)
    {
        var stop = _tabStops[index];
        _focused = stop.Id;
        _focusText = stop.Text;
        _focusVisible = true;
        RequestUpdate();
        if (_rects.TryGetValue(stop.Id, out var rect))
            ScrollIntoFocus(stop.Element, rect);
    }

    /// <summary>Scrolls every scroll around <paramref name="element"/>, innermost first, the least that shows
    /// <paramref name="rect"/> whole with <see cref="FocusScrollMargin"/> round it, from the next frame, worked out
    /// from this frame's layout: each scroll moves the rect by what it scrolled before the next one out sees it. A
    /// scroll that <see cref="ScrollsToFocusItself"/> is left alone, the rect cut to what it shows.</summary>
    private void ScrollIntoFocus(int element, UiRect rect)
    {
        var item = rect;
        for (var index = element; index >= 0;)
        {
            ref var e = ref _tree[index];
            if (e.Layer != 0) return;
            var id = e.Id;
            var parent = e.Parent;
            var frame = new UiRect(e.X, e.Y, e.W, e.H);
            var scroll = id != 0 && _scrollIds.Contains(id) ? ScrollStateOf(id) : null;
            if (scroll != null)
            {
                var view = _contentRects.TryGetValue(id, out var content) ? content : frame;
                item = scroll.FocusPlacedFrame == _frame ? Within(item, view, scroll) : BringIntoView(scroll, view, item);
            }
            index = parent;
        }
    }

    private UiRect BringIntoView(ScrollState scroll, UiRect view, UiRect item)
    {
        var dx = scroll.ScrollsX ? IntoViewWithMargin(view.X, view.Right, item.X, item.Right) : 0f;
        var dy = scroll.ScrollsY ? IntoViewWithMargin(view.Y, view.Bottom, item.Y, item.Bottom) : 0f;
        dx = MoveOffset(scroll.GlideX, ref scroll.OffsetX, dx, scroll.MaxX);
        dy = MoveOffset(scroll.GlideY, ref scroll.OffsetY, dy, scroll.MaxY);
        return item with { X = item.X - dx, Y = item.Y - dy };
    }

    /// <summary><paramref name="item"/> cut, along the axes <paramref name="scroll"/> scrolls, to what
    /// <paramref name="view"/> shows of it, or to the view's edge nearest it when it shows none.</summary>
    private static UiRect Within(UiRect item, UiRect view, ScrollState scroll)
    {
        var (x, right) = scroll.ScrollsX ? Clamp(item.X, item.Right, view.X, view.Right) : (item.X, item.Right);
        var (y, bottom) = scroll.ScrollsY ? Clamp(item.Y, item.Bottom, view.Y, view.Bottom) : (item.Y, item.Bottom);
        return new UiRect(x, y, right - x, bottom - y);

        static (float Start, float End) Clamp(float start, float end, float min, float max) =>
            (Math.Clamp(start, min, max), Math.Clamp(end, min, max));
    }

    /// <summary>How far a scroll showing <paramref name="viewStart"/> to <paramref name="viewEnd"/> must move to show
    /// <paramref name="itemStart"/> to <paramref name="itemEnd"/> whole with <see cref="FocusScrollMargin"/> round it,
    /// or as much margin as the view has room for; an item too big for the view shows its start.</summary>
    private float IntoViewWithMargin(float viewStart, float viewEnd, float itemStart, float itemEnd)
    {
        var margin = Math.Clamp((viewEnd - viewStart - (itemEnd - itemStart)) / 2f, 0f, FocusScrollMargin);
        return IntoView(viewStart + margin, viewEnd - margin, itemStart, itemEnd);
    }

    /// <summary>Moves <paramref name="offset"/> by <paramref name="by"/>, kept within 0 and <paramref name="max"/>,
    /// gliding there when the theme glides the wheel, and returns how far it moves.</summary>
    private float MoveOffset(ScrollGlide glide, ref float offset, float by, float max)
    {
        if (by == 0f) return 0f;
        var target = Math.Clamp(offset + by, 0f, MathF.Max(0f, max));
        var moved = target - offset;
        if (moved == 0f) return 0f;
        if (Theme.ScrollGlide != null)
            glide.Retarget(offset, target);
        else
            offset = target;
        RequestUpdate();
        return moved;
    }

    /// <summary>Once focus has settled for the frame: notes the stop focused in its group, aims the right stick for
    /// the next frame, and notes whether there were stops to bring focus to.</summary>
    private void EndFocus()
    {
        _hadTabStops = _tabStops.Count > 0;
        var at = IndexOfStop(_focused);
        if (at >= 0)
        {
            var stop = _tabStops[at];
            var group = stop.Group;
            for (var depth = 0; group != 0 && depth < 64; depth++)
            {
                if (_focusGroupMemory.TryGetValue(group, out var memory))
                    _focusGroupMemory[group] = memory with { Stop = stop.Id };
                if (!_focusGroupParent.TryGetValue(group, out group)) break;
            }
        }
        AimGamepadScroll(at < 0 ? -1 : _tabStops[at].Element);
    }

    private void PruneFocusGroups()
    {
        _expiredStates.Clear();
        foreach (var (id, memory) in _focusGroupMemory)
        {
            if (_frame - memory.Seen > StateLifetimeFrames)
                _expiredStates.Add(id);
        }
        foreach (var id in _expiredStates)
        {
            _focusGroupMemory.Remove(id);
            _focusGroupParent.Remove(id);
        }
    }
}
