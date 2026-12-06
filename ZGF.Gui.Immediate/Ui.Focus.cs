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

/// <summary>How a <see cref="Ui.FocusGroup(int, FocusOrder)"/> orders its stops for the d-pad.</summary>
public enum FocusOrder
{
    /// <summary>In no order: the d-pad goes to the nearest stop that way, wherever it was recorded.</summary>
    None,

    /// <summary>A column: down goes to the next of its stops recorded, up to the one before, whatever their widths
    /// and places; left and right, and down from its last or up from its first, leave it.</summary>
    Vertical,

    /// <summary>A row: right goes to the next of its stops recorded, left to the one before; up and down, and past
    /// either end, leave it.</summary>
    Horizontal,
}

/// <summary>Where a d-pad stroke declared by <see cref="Ui.FocusRoute"/> or <see cref="Ui.FocusExit(int, FocusDirection, FocusTarget)"/>
/// takes focus: onto a stop, into a group, or nowhere, the stroke taken.</summary>
public abstract record FocusTarget
{
    private FocusTarget()
    {
    }

    /// <summary>Onto the stop with id <see cref="Stop"/>, scrolled into view.</summary>
    public sealed record ToStop(int Stop) : FocusTarget;

    /// <summary>Into the <see cref="Ui.FocusGroup(int)"/> with id <see cref="Group"/>, as <see cref="Ui.FocusInto(int, bool)"/>
    /// lands: on the stop it remembers when <see cref="Remembered"/> and that stop can be reached, else on the first of
    /// its stops shown whole, or failing that shown at all.</summary>
    public sealed record ToGroup(int Group, bool Remembered = true) : FocusTarget;

    /// <summary>Nowhere: focus stays where it is and the stroke is taken, so nothing reading after sees it and no
    /// move asked for by <see cref="Ui.MoveFocus(FocusDirection)"/> is made instead.</summary>
    public sealed record Block : FocusTarget;
}

public abstract partial class Ui
{
    /// <summary>The room, in points, focus scrolling leaves between the focused element and the edge of a scroll it
    /// is brought into, where the scroll is big enough for it: 20 unless set, more where a focus ring stands outside what
    /// has focus or the scroll's edge fades out. Kept across frames.</summary>
    public float FocusScrollMargin { get; set; } = 20f;

    /// <summary>A stop recorded this frame: its id, whether it takes text, the element open when it was recorded,
    /// whose ancestors are what clip and scroll it, the innermost <see cref="FocusGroup(int)"/> it is in, or 0, and the
    /// input <see cref="Layer"/> it was recorded in, or 0 outside every layer.</summary>
    private readonly record struct TabStopEntry(int Id, FocusText Text, int Element, int Group, int Layer);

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

    /// <summary>The stop last focused in a <see cref="FocusGroup(int)"/>, 0 for none yet, the frame the group
    /// was last recorded in, for dropping it once unused, and the <see cref="StateScope"/> it was recorded in, 0 for
    /// none, which keeps it while kept.</summary>
    private readonly record struct FocusGroupMemory(int Stop, long Seen, int Owner);

    /// <summary>Where a <see cref="FocusGroup(int)"/> was recorded this frame: the group it is in, or 0, the input
    /// <see cref="Layer"/> it is in, or 0, and how it orders its stops. The same every time it is recorded in a
    /// frame.</summary>
    private readonly record struct FocusGroupShape(int Parent, int Layer, FocusOrder Order);

    /// <summary>A route or exit declared this frame: where it takes focus, and the input <see cref="Layer"/> it was
    /// declared in, whose stops alone it applies to.</summary>
    private readonly record struct DeclaredFocus(FocusTarget Target, int Layer);

    /// <summary>What resolving a d-pad stroke did: moved focus, kept it where it was and took the stroke, or found
    /// nothing to do and left the stroke for what reads after.</summary>
    private enum FocusResult : byte
    {
        Moved,
        Blocked,
        Unhandled,
    }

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

    /// <summary>What each group remembers, kept across frames.</summary>
    private readonly Dictionary<int, FocusGroupMemory> _focusGroupMemory = new();

    /// <summary>Each <see cref="FocusGroup(int)"/> recorded this frame, cleared as the next begins: a stop is in every
    /// group around its own, which each remember it, though entering by direction looks only at the innermost.</summary>
    private readonly Dictionary<int, FocusGroupShape> _focusGroupShapes = new();

    /// <summary>The <see cref="FocusRoute"/>s declared this frame, by stop and direction.</summary>
    private readonly Dictionary<(int Stop, FocusDirection Direction), DeclaredFocus> _focusRoutes = new();

    /// <summary>The <see cref="FocusExit(int, FocusDirection, FocusTarget)"/>s declared this frame, by group and direction.</summary>
    private readonly Dictionary<(int Group, FocusDirection Direction), DeclaredFocus> _focusExits = new();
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
    /// in counts. What a group remembers is dropped once it goes unrecorded for about a thousand frames, unless it
    /// is recorded inside a <see cref="StateScope"/> that is kept, as a hidden tab's widget state is.
    /// </summary>
    public Scope FocusGroup(int id) => FocusGroup(id, FocusOrder.None);

    /// <inheritdoc cref="FocusGroup(int)"/>
    public Scope FocusGroup(string id) => FocusGroup(GetId(id), FocusOrder.None);

    /// <summary>
    /// A <see cref="FocusGroup(int)"/> whose stops the d-pad steps through in the order they are recorded this frame,
    /// as <paramref name="order"/> says, rather than to the nearest: so a narrow stop under a wide one is reached
    /// going down a column, where the nearest that way may lie beside it. Stops in groups inside it count as its own,
    /// in the order recorded; stops not recorded this frame, or that no scroll can bring into view, are passed over.
    /// Off either end of it, or across it, focus goes by the exits declared around it
    /// (<see cref="FocusExit(int, FocusDirection, FocusTarget)"/>), else to the nearest stop that way outside it,
    /// never back into it, even to one a group remembers. A group recorded more than once in a frame must be
    /// recorded in the same group, layer and order each time, never inside itself, and an ordered group never inside
    /// another in its layer: each throws <see cref="InvalidOperationException"/>.
    /// </summary>
    public Scope FocusGroup(int id, FocusOrder order)
    {
        if (!Enum.IsDefined(order))
            throw new ArgumentOutOfRangeException(nameof(order), order, "Not a focus order.");
        if (_focusGroups.Contains(id))
            throw new InvalidOperationException($"Focus group {id} is recorded inside itself.");
        var shape = new FocusGroupShape(_focusGroups.Count > 0 ? _focusGroups.Peek() : 0, RecordingLayer, order);
        if (_focusGroupShapes.TryGetValue(id, out var recorded))
        {
            if (recorded != shape)
                throw new InvalidOperationException(
                    $"Focus group {id} is recorded twice this frame, as {recorded} and as {shape}: give each place a group of its own.");
        }
        else
        {
            if (order != FocusOrder.None && OrderedAround(shape.Parent, shape.Layer) != 0)
                throw new InvalidOperationException(
                    $"Ordered focus group {id} is recorded inside ordered focus group {OrderedAround(shape.Parent, shape.Layer)}; ordered groups do not nest.");
            _focusGroupShapes[id] = shape;
        }
        var owner = _stateOwners.Count > 0 ? _stateOwners.Peek() : 0;
        _focusGroupMemory[id] = _focusGroupMemory.TryGetValue(id, out var memory)
            ? memory with { Seen = _frame, Owner = owner }
            : new FocusGroupMemory(0, _frame, owner);
        _focusGroups.Push(id);
        return BeginScope(ScopeKind.FocusGroup);
    }

    /// <inheritdoc cref="FocusGroup(int, FocusOrder)"/>
    public Scope FocusGroup(string id, FocusOrder order) => FocusGroup(GetId(id), order);

    /// <summary>
    /// Declares, for this frame, where a d-pad stroke <paramref name="direction"/> takes focus from the stop
    /// <paramref name="stop"/>: before anything else is looked at, onto a stop, into a group or, with
    /// <see cref="FocusTarget.Block"/>, nowhere, the stroke taken. A target not recorded this frame, in another input
    /// <see cref="Layer"/> or that no scroll can bring into view is passed over, and focus goes as if the route were
    /// not declared; a target that is the stop itself keeps focus there and takes the stroke. The route applies only
    /// while the stop is in the layer it is declared in. Declare it every frame it should hold, while recording,
    /// before or after the stop; <see cref="MoveFocus(FocusDirection)"/> follows it too. Declaring a different target
    /// for the same stop and direction in a frame throws <see cref="InvalidOperationException"/>.
    /// </summary>
    /// <remarks>
    /// A stroke from a focused stop is resolved in this order, each step tried only when the one before gives nothing:
    /// the stop's route; the next stop of the ordered group it is in (<see cref="FocusGroup(int, FocusOrder)"/>); then,
    /// for each group around it with an exit that way (<see cref="FocusExit(int, FocusDirection, FocusTarget)"/>),
    /// innermost first, the nearest of that group's stops that way, then the exit; and last the nearest stop that way
    /// anywhere, as without any declaration. Routes, exits and orders reach no further than the input layer they are
    /// declared in. On the frame a layer opens, the stops recorded under it before it began still count, as they
    /// always have, and a stroke with nothing focused lands on the first stop recorded, which may be under it.
    /// </remarks>
    public void FocusRoute(int stop, FocusDirection direction, FocusTarget target) =>
        Declare(_focusRoutes, "route", stop, direction, target);

    /// <summary>
    /// Declares, for this frame, where a d-pad stroke <paramref name="direction"/> leaving the
    /// <see cref="FocusGroup(int)"/> <paramref name="group"/> takes focus: from any of its stops, once none of its own
    /// stops lies that way (or, from an ordered group, past its end or across it), onto a stop, into a group or, with
    /// <see cref="FocusTarget.Block"/>, nowhere, the stroke taken. A group around it with an exit too looks among its
    /// own stops first again, then takes its exit. A target that cannot be reached is passed over, as for
    /// <see cref="FocusRoute"/>, whose remarks give the whole order. The exit applies only in the layer it is declared
    /// in, to a group recorded in that layer; declaring a different target for the same group and direction in a frame
    /// throws <see cref="InvalidOperationException"/>.
    /// </summary>
    public void FocusExit(int group, FocusDirection direction, FocusTarget target) =>
        Declare(_focusExits, "exit", group, direction, target);

    /// <inheritdoc cref="FocusExit(int, FocusDirection, FocusTarget)"/>
    public void FocusExit(string group, FocusDirection direction, FocusTarget target) =>
        FocusExit(GetId(group), direction, target);

    private void Declare(Dictionary<(int, FocusDirection), DeclaredFocus> declared, string kind, int source,
        FocusDirection direction, FocusTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!Enum.IsDefined(direction))
            throw new ArgumentOutOfRangeException(nameof(direction), direction, "Not a focus direction.");
        var noTarget = target switch
        {
            FocusTarget.ToStop toStop => toStop.Stop == 0,
            FocusTarget.ToGroup toGroup => toGroup.Group == 0,
            FocusTarget.Block => false,
            _ => throw new ArgumentOutOfRangeException(nameof(target), target, "Not a focus target."),
        };
        if (source == 0 || noTarget)
            throw new ArgumentException($"A focus {kind} goes from and to ids other than 0.");
        var declaration = new DeclaredFocus(target, RecordingLayer);
        if (declared.TryGetValue((source, direction), out var had))
        {
            if (had != declaration)
                throw new InvalidOperationException(
                    $"Focus {kind} {direction} from {source} is declared twice this frame, as {had} and as {declaration}.");
            return;
        }
        declared[(source, direction)] = declaration;
    }

    private void BeginFocusDeclarations()
    {
        _focusGroupShapes.Clear();
        _focusRoutes.Clear();
        _focusExits.Clear();
    }

    /// <summary>Says that the scroll with <paramref name="scrollId"/> brings focus into view itself, as a row of cards
    /// paging a page at a time does: a move of focus by direction or Tab then scrolls the scrolls around it, but not
    /// this one. Call it every frame it should hold, while recording.</summary>
    public void ScrollsToFocusItself(int scrollId) => GetState<ScrollState>(scrollId).FocusPlacedFrame = _frame;

    /// <summary>The elements of this frame that focus inside shows whole (<see cref="ShowWholeWithFocus"/>), by index.</summary>
    private readonly HashSet<int> _shownWithFocus = new();

    /// <summary>Says the element being recorded is brought into view whole as focus moves onto a stop inside it, as a
    /// shelf's title with its cards is, rather than the stop alone: the scrolls around it show all of it with
    /// <see cref="FocusScrollMargin"/> round it, or its start where it is taller or wider than they are. Scrolls inside it
    /// still show only the stop. Call it every frame it should hold, while the element is open.</summary>
    public void ShowWholeWithFocus()
    {
        if (_open.Count > 0)
            _shownWithFocus.Add(_open.Peek());
    }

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
                var landing = StopInto(into.Group, into.Remembered, layer: null);
                if (landing >= 0)
                    FocusStop(landing);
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
    /// nothing took moves it that way, taking the stroke when it moves focus, and refusing it (<see cref="UiInput.RefuseGamepad"/>) when a route blocks it. Whether focus moved
    /// or a stroke was taken, either of which stands in for a move <see cref="MoveFocus(FocusDirection)"/> asked for.</summary>
    private bool TraverseByGamepad()
    {
        var entry = _entryAsked;
        _entryAsked = false;
        if (_tabStops.Count == 0) return false;
        var handled = entry && _focused == 0 && EnterFocus();
        var strokes = _input.Gamepad;
        var i = 0;
        while (i < strokes.Count)
        {
            var direction = DirectionOf(strokes[i].Button);
            var result = direction == null ? FocusResult.Unhandled : FocusToward(direction.Value);
            switch (result)
            {
                case FocusResult.Moved:
                    _input.TakeGamepadAt(i);
                    handled = true;
                    break;
                case FocusResult.Blocked:
                    _input.RefuseGamepadAt(i);
                    handled = true;
                    break;
                case FocusResult.Unhandled:
                    i++;
                    break;
                default:
                    throw new InvalidOperationException($"Unknown focus result {result}.");
            }
        }
        return handled;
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

    /// <summary>Moves focus <paramref name="direction"/> from the focused stop as the frame's declarations say, in the
    /// order <see cref="FocusRoute"/>'s remarks give: its route, the next stop of its ordered group, the stops and
    /// then the exit of each group around it with an exit that way, innermost first, and last the nearest stop that way
    /// anywhere (<see cref="MoveToNearest"/>), leaving out the ordered group it stepped off. With nothing focused, to
    /// the first stop that shows. What it did.</summary>
    private FocusResult FocusToward(FocusDirection direction)
    {
        if (_focused == 0) return EnterFocus() ? FocusResult.Moved : FocusResult.Unhandled;
        if (!_rects.TryGetValue(_focused, out var fromRect)) return FocusResult.Unhandled;
        var at = IndexOfStop(_focused);
        if (at < 0) return MoveToNearest(direction, fromRect, within: 0, without: 0);
        var from = _tabStops[at];

        var route = DeclaredFor(_focusRoutes, from.Id, direction, from.Layer);
        if (route != null)
        {
            var routed = MoveTo(route, from.Layer);
            if (routed != FocusResult.Unhandled) return routed;
        }

        var ordered = OrderedAround(PolicyGroupOf(from), from.Layer);
        if (ordered != 0)
        {
            var next = NextInOrder(ordered, at, direction);
            if (next >= 0)
            {
                FocusStop(next);
                return FocusResult.Moved;
            }
        }

        for (var group = PolicyGroupOf(from); group != 0; group = PolicyParentOf(group))
        {
            var exit = DeclaredFor(_focusExits, group, direction, from.Layer);
            if (exit == null) continue;
            var inside = MoveToNearest(direction, fromRect, within: group, without: ordered);
            if (inside != FocusResult.Unhandled) return inside;
            var exited = MoveTo(exit, from.Layer);
            if (exited != FocusResult.Unhandled) return exited;
        }

        return MoveToNearest(direction, fromRect, within: 0, without: ordered);
    }

    /// <summary>Moves focus to the nearest stop in <paramref name="direction"/> from <paramref name="fromRect"/>, as laid
    /// out this frame, among the stops of the group <paramref name="within"/> (any, for 0) that are not in the group
    /// <paramref name="without"/> (none, for 0). Candidates lie past the focused element's centre that way; those
    /// overlapping it across the direction come before any that do not, then the nearest by the gap along the
    /// direction plus twice the offset of their centres across it, the first recorded on a tie. Entering a
    /// <see cref="FocusGroup(int)"/> lands on the stop it remembers. Moved, or unhandled with none.</summary>
    private FocusResult MoveToNearest(FocusDirection direction, UiRect fromRect, int within, int without)
    {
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
            if (within != 0 && !InPolicyGroup(stop, within)) continue;
            if (without != 0 && InPolicyGroup(stop, without)) continue;
            if (!Reachable(stop.Element, rect, throughScrolls: true)) continue;
            best = i;
            bestInBeam = inBeam;
            bestScore = score;
        }
        if (best < 0) return FocusResult.Unhandled;
        // The stop a group remembers has that group as its innermost, as the nearest has, so it is in within and out
        // of without as the nearest is.
        FocusStop(RememberedIn(_tabStops[best].Group, GroupOfStop(_focused), best));
        return FocusResult.Moved;
    }

    /// <summary>Moves focus to <paramref name="target"/> from a stop in input layer <paramref name="layer"/>: moved;
    /// blocked, for a block or a target that is the focused stop; or unhandled, for a target not recorded this frame
    /// in that layer or that no scroll can bring into view.</summary>
    private FocusResult MoveTo(FocusTarget target, int layer)
    {
        int to;
        switch (target)
        {
            case FocusTarget.ToStop toStop:
                to = IndexOfStop(toStop.Stop);
                if (to < 0 || _tabStops[to].Layer != layer || !_rects.TryGetValue(toStop.Stop, out var rect)
                    || !Reachable(_tabStops[to].Element, rect, throughScrolls: true))
                    return FocusResult.Unhandled;
                break;
            case FocusTarget.ToGroup toGroup:
                to = StopInto(toGroup.Group, toGroup.Remembered, layer);
                if (to < 0) return FocusResult.Unhandled;
                break;
            case FocusTarget.Block:
                return FocusResult.Blocked;
            default:
                throw new InvalidOperationException($"Unknown focus target {target}.");
        }
        if (_tabStops[to].Id == _focused) return FocusResult.Blocked;
        FocusStop(to);
        return FocusResult.Moved;
    }

    /// <summary>What <paramref name="declared"/> holds for <paramref name="source"/> and <paramref name="direction"/>,
    /// if it was declared in input layer <paramref name="layer"/>; else null.</summary>
    private static FocusTarget? DeclaredFor(Dictionary<(int, FocusDirection), DeclaredFocus> declared, int source,
        FocusDirection direction, int layer) =>
        declared.TryGetValue((source, direction), out var declaration) && declaration.Layer == layer
            ? declaration.Target
            : null;

    /// <summary>The index of the next stop after the one at <paramref name="at"/>, in record order, of the ordered
    /// group <paramref name="group"/> going <paramref name="direction"/>, passing over any that no scroll can bring into
    /// view; -1 past its end, or across its axis.</summary>
    private int NextInOrder(int group, int at, FocusDirection direction)
    {
        var order = _focusGroupShapes[group].Order;
        var by = (order, direction) switch
        {
            (FocusOrder.Vertical, FocusDirection.Down) or (FocusOrder.Horizontal, FocusDirection.Right) => 1,
            (FocusOrder.Vertical, FocusDirection.Up) or (FocusOrder.Horizontal, FocusDirection.Left) => -1,
            (FocusOrder.Vertical or FocusOrder.Horizontal, _) => 0,
            _ => throw new InvalidOperationException($"Focus group {group} is not ordered ({order})."),
        };
        if (by == 0) return -1;
        for (var i = at + by; i >= 0 && i < _tabStops.Count; i += by)
        {
            var stop = _tabStops[i];
            if (!InPolicyGroup(stop, group) || !_rects.TryGetValue(stop.Id, out var rect)) continue;
            if (Reachable(stop.Element, rect, throughScrolls: true))
                return i;
        }
        return -1;
    }

    /// <summary>The innermost group of <paramref name="stop"/> whose routes, exits and order apply to it: its own,
    /// when recorded in the stop's input layer, else 0.</summary>
    private int PolicyGroupOf(TabStopEntry stop) =>
        stop.Group != 0 && _focusGroupShapes[stop.Group].Layer == stop.Layer ? stop.Group : 0;

    /// <summary>The group <paramref name="group"/> is in, while that is in the same input layer, else 0: a layer
    /// recorded inside a group is cut off from it.</summary>
    private int PolicyParentOf(int group)
    {
        var shape = _focusGroupShapes[group];
        return shape.Parent != 0 && _focusGroupShapes[shape.Parent].Layer == shape.Layer ? shape.Parent : 0;
    }

    /// <summary>The ordered group <paramref name="group"/> is, or is in, within input layer <paramref name="layer"/>;
    /// 0 for none.</summary>
    private int OrderedAround(int group, int layer)
    {
        while (group != 0)
        {
            var shape = _focusGroupShapes[group];
            if (shape.Layer != layer) return 0;
            if (shape.Order != FocusOrder.None) return group;
            group = shape.Parent;
        }
        return 0;
    }

    /// <summary>Whether <paramref name="stop"/> is in <paramref name="group"/>, or a group inside it, within the input
    /// layer the group is in.</summary>
    private bool InPolicyGroup(TabStopEntry stop, int group) =>
        _focusGroupShapes.TryGetValue(group, out var shape) && shape.Layer == stop.Layer && InGroup(stop.Group, group);

    /// <summary>The index of the stop <see cref="FocusInto(int, bool)"/> lands on in <paramref name="group"/>, among
    /// those in input layer <paramref name="layer"/> when one is given; -1 for none.</summary>
    private int StopInto(int group, bool remembered, int? layer)
    {
        if (remembered && _focusGroupMemory.TryGetValue(group, out var memory) && memory.Stop != 0)
        {
            var at = IndexOfStop(memory.Stop);
            if (at >= 0 && InGroup(_tabStops[at].Group, group) && (layer == null || _tabStops[at].Layer == layer)
                && _rects.TryGetValue(memory.Stop, out var rect) && Reachable(_tabStops[at].Element, rect, throughScrolls: true))
                return at;
        }
        var partly = -1;
        for (var i = 0; i < _tabStops.Count; i++)
        {
            var stop = _tabStops[i];
            if (!InGroup(stop.Group, group) || !_rects.TryGetValue(stop.Id, out var rect)) continue;
            if (layer != null && stop.Layer != layer) continue;
            if (!Shown(stop.Element, rect, throughScrolls: false, out var shown)) continue;
            if (shown == rect) return i;
            if (partly < 0)
                partly = i;
        }
        return partly;
    }

    /// <summary>Whether a stop whose innermost group is <paramref name="inner"/> is in <paramref name="group"/>: that
    /// group, or one inside it, as recorded this frame. Ends, as a group is recorded in itself never and in one other
    /// only, recorded before it.</summary>
    private bool InGroup(int inner, int group)
    {
        while (inner != 0)
        {
            if (inner == group) return true;
            if (!_focusGroupShapes.TryGetValue(inner, out var shape)) return false;
            inner = shape.Parent;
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
            // Inner scrolls have already moved the stop within the element, which they never move.
            if (_shownWithFocus.Contains(index))
                item = Union(item, frame);
            var scroll = id != 0 && _scrollIds.Contains(id) ? ScrollStateOf(id) : null;
            if (scroll != null)
            {
                var view = _contentRects.TryGetValue(id, out var content) ? content : frame;
                item = scroll.FocusPlacedFrame == _frame ? Within(item, view, scroll) : BringIntoView(scroll, view, item);
            }
            index = parent;
        }
    }

    private static UiRect Union(UiRect a, UiRect b)
    {
        var x = MathF.Min(a.X, b.X);
        var y = MathF.Min(a.Y, b.Y);
        return new UiRect(x, y, MathF.Max(a.Right, b.Right) - x, MathF.Max(a.Bottom, b.Bottom) - y);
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
            for (var group = stop.Group; group != 0; group = _focusGroupShapes[group].Parent)
            {
                if (_focusGroupMemory.TryGetValue(group, out var memory))
                    _focusGroupMemory[group] = memory with { Stop = stop.Id };
            }
        }
        AimGamepadScroll(at < 0 ? -1 : _tabStops[at].Element);
    }

    private void PruneFocusGroups()
    {
        _expiredStates.Clear();
        foreach (var (id, memory) in _focusGroupMemory)
        {
            if (_frame - memory.Seen > StateLifetimeFrames && (memory.Owner == 0 || !_keptStates.ContainsKey(memory.Owner)))
                _expiredStates.Add(id);
        }
        foreach (var id in _expiredStates)
            _focusGroupMemory.Remove(id);
    }
}
