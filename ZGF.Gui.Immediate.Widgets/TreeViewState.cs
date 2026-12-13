using System.Diagnostics.CodeAnalysis;

namespace ZGF.Gui.Immediate.Widgets;

/// <summary>What a tree row shows: its label and icon, the label's color (0 for the theme's), the
/// tooltip, and muted text after the label, <paramref name="SecondaryBold"/> drawn bold after
/// <paramref name="Secondary"/> to stand out, keeping its room as long as the label does while
/// <paramref name="Secondary"/> gives up its own first. A <paramref name="Spinning"/> row shows the
/// spinner in its icon's place, in the icon's color when it has one, for work the row's node is doing.
/// <paramref name="Badges"/> follow the text, in order, and keep their room as long as the label does.
/// A <paramref name="BadgesSpinning"/> row shows the spinner in its badges' place instead, for work
/// that will change them, so the label stays where it is.</summary>
public readonly record struct TreeRow(string Label, UiIcon? Icon = null, uint LabelColor = 0, string? Tooltip = null, string? Secondary = null,
    string? SecondaryBold = null, bool Spinning = false, IReadOnlyList<TreeBadge>? Badges = null, bool BadgesSpinning = false);

/// <summary>A small glyph and its text drawn in one color after a tree row's text, such as a branch's
/// commits to push: an up arrow and a count.</summary>
public readonly record struct TreeBadge(IconGlyph Glyph, string Text, uint Color);

/// <summary>A node's children as a model gives them: the nodes, or, while it has none to give, one row
/// shown in their place, such as one saying they are loading or why they could not be read. That row
/// is no node: it cannot be selected or expanded.</summary>
public readonly struct TreeChildren<TNode>
{
    private TreeChildren(IReadOnlyList<TNode> nodes, TreeRow? placeholderRow)
    {
        Nodes = nodes;
        PlaceholderRow = placeholderRow;
    }

    /// <summary>The children; none when <see cref="PlaceholderRow"/> is shown instead.</summary>
    public IReadOnlyList<TNode> Nodes { get; }

    /// <summary>The row shown in place of the children; null when there are children to show.</summary>
    public TreeRow? PlaceholderRow { get; }

    public static TreeChildren<TNode> Of(IReadOnlyList<TNode> nodes) => new(nodes, null);

    public static TreeChildren<TNode> Placeholder(TreeRow row) => new([], row);
}

/// <summary>The app's hierarchy as <see cref="UiWidgets.TreeView{TNode}"/> reads it. Children are
/// asked for when a node is expanded, and again only after
/// <see cref="TreeViewState{TNode}.Refresh"/>; rows only for the nodes in view.</summary>
public interface ITreeModel<TNode>
{
    bool HasChildren(TNode node);
    TreeChildren<TNode> GetChildren(TNode node);
    TreeRow Row(TNode node);

    /// <summary>What tells <paramref name="node"/> apart from its siblings, as the app knows it, such as its
    /// name; it need be unique among them only. Tests find its row by the keys of it and of every node above
    /// it, each a <see cref="TestSegment.Keyed"/>, under the tree's test path, wherever the row moves. Asked
    /// only while a test wants a snapshot.</summary>
    string KeyOf(TNode node);
}

/// <summary>
/// A tree view's expansion, selection and scroll requests, owned by the app. Nodes are told apart
/// by <see cref="Comparer"/>, so expansion follows a node wherever it moves. The selection is one
/// node, <see cref="Selected"/>, the one keys move from and a menu or activation is for; a tree
/// drawn with <c>multiSelect</c> adds others to it (<see cref="SelectedNodes"/>), which are kept
/// only while their rows show. The visible rows are
/// flattened once and patched as nodes expand and collapse, so a frame costs only the rows in
/// view however large the tree.
/// </summary>
public sealed class TreeViewState<TNode> where TNode : notnull
{
    /// <summary>A row of the tree as shown: a node, or the placeholder row its parent <see cref="Node"/>
    /// shows in place of its children.</summary>
    internal readonly record struct FlatRow(TNode Node, int Depth, TreeRow? PlaceholderRow = null)
    {
        public bool IsPlaceholder => PlaceholderRow != null;
    }

    private readonly HashSet<TNode> _expanded;
    private readonly HashSet<TNode> _ancestors;
    private readonly HashSet<TNode> _others;
    private readonly List<FlatRow> _scratch = new();
    private object? _roots;
    private int _rootCount;
    private object? _model;
    private bool _dirty = true;
    private int _selectedIndex = -1;
    private int _rowsVersion;
    private int _selectionMissingAt = -1;
    private int _scrollMissingAt = -1;
    private TNode? _scrollNode;
    private bool _hasScrollNode;
    private bool _selectionMoved;
    private bool _revealing;
    private TNode? _anchor;
    private bool _hasAnchor;
    private int _selectionVersion;

    public TreeViewState(IEqualityComparer<TNode>? comparer = null)
    {
        Comparer = comparer ?? EqualityComparer<TNode>.Default;
        _expanded = new HashSet<TNode>(Comparer);
        _ancestors = new HashSet<TNode>(Comparer);
        _others = new HashSet<TNode>(Comparer);
    }

    public IEqualityComparer<TNode> Comparer { get; }

    public bool HasSelection { get; private set; }

    /// <summary>The selected node; meaningful only while <see cref="HasSelection"/>.</summary>
    public TNode? Selected { get; private set; }

    /// <summary>The selected node, when one is.</summary>
    public bool TryGetSelected([MaybeNullWhen(false)] out TNode node)
    {
        if (!HasSelection)
        {
            node = default;
            return false;
        }
        node = Selected!;
        return true;
    }

    /// <summary>How many nodes are selected: <see cref="Selected"/> and those added to it.</summary>
    public int SelectedCount => HasSelection ? 1 + _others.Count : 0;

    /// <summary>Whether <paramref name="node"/> is <see cref="Selected"/> or one added to it.</summary>
    public bool IsSelected(TNode node) =>
        HasSelection && (Comparer.Equals(Selected!, node) || _others.Contains(node));

    /// <summary>Every node selected, in the order their rows show; <see cref="Selected"/> last when
    /// it is hidden under a collapsed parent.</summary>
    public List<TNode> SelectedNodes
    {
        get
        {
            var nodes = new List<TNode>(SelectedCount);
            if (!HasSelection)
                return nodes;
            var shown = false;
            foreach (var row in Rows)
            {
                if (row.IsPlaceholder || !IsSelected(row.Node))
                    continue;
                nodes.Add(row.Node);
                shown |= Comparer.Equals(row.Node, Selected!);
            }
            if (!shown)
                nodes.Add(Selected!);
            return nodes;
        }
    }

    /// <summary>Changes each time the nodes selected change, to tell whether they did over a call.</summary>
    internal int SelectionVersion => _selectionVersion;

    /// <summary>How many rows are showing, as of the last frame.</summary>
    public int VisibleCount => Rows.Count;

    internal List<FlatRow> Rows { get; } = new();

    public bool IsExpanded(TNode node) => _expanded.Contains(node);

    public void SetExpanded(TNode node, bool expanded)
    {
        if (expanded ? _expanded.Add(node) : _expanded.Remove(node))
            _dirty = true;
    }

    public void CollapseAll()
    {
        _expanded.Clear();
        _dirty = true;
    }

    /// <summary>Selects <paramref name="node"/> and, unless told otherwise, scrolls it into view.
    /// A node under a collapsed parent stays selected but hidden until it shows, as does a showing
    /// selection whose parent collapses. When the selected node is gone, the selection moves up to the
    /// nearest node still showing, which the next <see cref="UiWidgets.TreeView{TNode}"/> reports as
    /// <see cref="TreeViewResult{TNode}.SelectionMoved"/>.</summary>
    public void Select(TNode node, bool scrollIntoView = true)
    {
        SelectOnly(node);
        _selectedIndex = -1;
        _selectionMissingAt = -1;
        _revealing = false;
        if (scrollIntoView)
            ScrollIntoView(node);
    }

    public void ClearSelection()
    {
        if (HasSelection)
            _selectionVersion++;
        Selected = default;
        HasSelection = false;
        _others.Clear();
        _hasAnchor = false;
        _anchor = default;
        _selectedIndex = -1;
        _selectionMissingAt = -1;
        _revealing = false;
    }

    /// <summary>Scrolls <paramref name="node"/> into view on the first frame it is showing.</summary>
    public void ScrollIntoView(TNode node)
    {
        _scrollNode = node;
        _hasScrollNode = true;
        _scrollMissingAt = -1;
    }

    /// <summary>Expands every node of <paramref name="path"/>, root first, but the last, then
    /// selects the last and scrolls it into view. It stays selected while the path is still loading
    /// its children, even when it showed elsewhere before, until it first shows.</summary>
    public void Reveal(IReadOnlyList<TNode> path)
    {
        if (path.Count == 0) return;
        for (var i = 0; i < path.Count - 1; i++)
            SetExpanded(path[i], true);
        Select(path[^1]);
        _revealing = true;
    }

    /// <summary>The root the selected row sits under, or the selected row itself when it is a root,
    /// as of the last frame; false when the selection is not showing.</summary>
    public bool TryGetSelectedRoot([MaybeNullWhen(false)] out TNode root)
    {
        var index = SelectedIndex;
        if (index < 0)
        {
            root = default;
            return false;
        }
        while (Rows[index].Depth > 0)
            index--;
        root = Rows[index].Node;
        return true;
    }

    /// <summary>Asks for children again: call after the hierarchy under expanded nodes changed.
    /// A different roots list, or a change in its count, is noticed without it.</summary>
    public void Refresh() => _dirty = true;

    internal void Sync(IReadOnlyList<TNode> roots, ITreeModel<TNode> model)
    {
        if (!_dirty && ReferenceEquals(roots, _roots) && roots.Count == _rootCount && ReferenceEquals(model, _model))
            return;

        var shown = ShownSelectionIndex();
        _ancestors.Clear();
        if (shown >= 0)
            CollectAncestors(shown);

        _dirty = false;
        _roots = roots;
        _rootCount = roots.Count;
        _model = model;
        Rows.Clear();
        Append(Rows, roots, 0, model);
        RowsChanged();
        EndRevealOnceShown();
        KeepOthersShown();

        if (shown < 0 || !TryGetSelected(out var selected)) return;
        _selectedIndex = -1;
        var deepest = -1;
        for (var i = 0; i < Rows.Count; i++)
        {
            if (Rows[i].IsPlaceholder)
                continue;
            var node = Rows[i].Node;
            if (Comparer.Equals(node, selected))
            {
                _selectedIndex = i;
                break;
            }
            if (_ancestors.Contains(node) && (deepest < 0 || Rows[i].Depth > Rows[deepest].Depth))
                deepest = i;
        }
        _ancestors.Clear();
        if (_selectedIndex >= 0) return;
        if (IsUnderCollapsed(deepest)) return;

        if (deepest >= 0)
            SelectAt(deepest);
        else
            ClearSelection();
        _selectionMoved = true;
    }

    /// <summary>The selection's row, or -1 while it is being revealed, so that it does not move off
    /// while its path loads.</summary>
    private int ShownSelectionIndex()
    {
        if (_revealing)
            return -1;
        return SelectedIndex;
    }

    private void EndRevealOnceShown()
    {
        if (!_revealing)
            return;
        if (SelectedIndex < 0)
            return;
        _revealing = false;
    }

    /// <summary>Whether the row at <paramref name="index"/>, the nearest showing ancestor of the selection,
    /// is collapsed, so the selection is only hidden rather than gone.</summary>
    private bool IsUnderCollapsed(int index)
    {
        if (index < 0)
            return false;
        return !_expanded.Contains(Rows[index].Node);
    }

    internal int SelectedIndex
    {
        get
        {
            if (!TryGetSelected(out var selected)) return -1;
            if (_selectedIndex >= 0 && _selectedIndex < Rows.Count && Comparer.Equals(Rows[_selectedIndex].Node, selected))
                return _selectedIndex;
            if (_selectionMissingAt == _rowsVersion) return -1;
            _selectedIndex = IndexOf(selected);
            if (_selectedIndex < 0) _selectionMissingAt = _rowsVersion;
            return _selectedIndex;
        }
    }

    /// <summary>True once after the selection moved or cleared because its node stopped showing.</summary>
    internal bool TakeSelectionMoved()
    {
        var moved = _selectionMoved;
        _selectionMoved = false;
        return moved;
    }

    /// <summary>Selects the node of the row at <paramref name="index"/>; nothing for a placeholder row.</summary>
    internal void SelectAt(int index)
    {
        if (Rows[index].IsPlaceholder)
            return;
        SelectOnly(Rows[index].Node);
        _selectedIndex = index;
        _selectionMissingAt = -1;
        _revealing = false;
    }

    /// <summary>Selects the node of the row at <paramref name="index"/> as <paramref name="change"/> says: alone; in or out
    /// of the selection, which keeps at least one node; or with every row from the anchor to it. Nothing for a placeholder
    /// row.</summary>
    internal void PickAt(int index, SelectionChange change)
    {
        if (Rows[index].IsPlaceholder)
            return;
        switch (change)
        {
            case SelectionChange.Toggle:
                ToggleAt(index);
                break;
            case SelectionChange.Extend:
                ExtendTo(index);
                break;
            default:
                SelectAt(index);
                break;
        }
    }

    /// <summary>Makes the node of the row at <paramref name="index"/>, already selected, the one keys move from and a
    /// menu is for, the others staying selected.</summary>
    internal void FocusSelectedAt(int index)
    {
        var node = Rows[index].Node;
        if (!_others.Remove(node))
            return;
        _others.Add(Selected!);
        Selected = node;
        _selectedIndex = index;
        _selectionMissingAt = -1;
        SetAnchor(node);
    }

    /// <summary>Selects every row showing a node, keeping <see cref="Selected"/> where it is, else the first.</summary>
    internal void SelectAllShown()
    {
        var first = NodeRowNear(0, 1);
        if (first < 0)
            return;
        if (!HasSelection || SelectedIndex < 0)
            SelectAt(first);
        foreach (var row in Rows)
        {
            if (!row.IsPlaceholder && !Comparer.Equals(row.Node, Selected!) && _others.Add(row.Node))
                _selectionVersion++;
        }
    }

    private void ToggleAt(int index)
    {
        var node = Rows[index].Node;
        if (!HasSelection)
        {
            SelectAt(index);
            return;
        }
        if (_others.Remove(node))
        {
            _selectionVersion++;
            SetAnchor(node);
            return;
        }
        if (!Comparer.Equals(node, Selected!))
        {
            _others.Add(Selected!);
            Selected = node;
            _selectedIndex = index;
            _selectionMissingAt = -1;
            _selectionVersion++;
            SetAnchor(node);
            return;
        }
        // The node keys move from is taken out: the nearest other selected row takes its place.
        var nearest = NearestOther(index);
        if (nearest < 0)
            return;
        _others.Remove(Rows[nearest].Node);
        Selected = Rows[nearest].Node;
        _selectedIndex = nearest;
        _selectionMissingAt = -1;
        _selectionVersion++;
        SetAnchor(node);
    }

    /// <summary>Selects every row from the anchor to the row at <paramref name="index"/>, which becomes
    /// <see cref="Selected"/>; with no anchor showing, that row alone.</summary>
    internal void ExtendTo(int index)
    {
        var from = _hasAnchor ? IndexOf(_anchor!) : -1;
        if (from < 0)
        {
            SelectAt(index);
            return;
        }
        var node = Rows[index].Node;
        Selected = node;
        HasSelection = true;
        _selectedIndex = index;
        _selectionMissingAt = -1;
        _revealing = false;
        _others.Clear();
        for (var i = Math.Min(from, index); i <= Math.Max(from, index); i++)
        {
            if (i != index && !Rows[i].IsPlaceholder)
                _others.Add(Rows[i].Node);
        }
        _selectionVersion++;
    }

    /// <summary>The row of the selected node nearest <paramref name="index"/> other than
    /// <see cref="Selected"/>; -1 when none shows.</summary>
    private int NearestOther(int index)
    {
        for (var distance = 1; index - distance >= 0 || index + distance < Rows.Count; distance++)
        {
            if (IsOtherAt(index + distance))
                return index + distance;
            if (IsOtherAt(index - distance))
                return index - distance;
        }
        return -1;
    }

    private bool IsOtherAt(int index) =>
        index >= 0 && index < Rows.Count && !Rows[index].IsPlaceholder && _others.Contains(Rows[index].Node);

    /// <summary>Selects <paramref name="node"/> alone and runs ranges from it.</summary>
    private void SelectOnly(TNode node)
    {
        if (!HasSelection || _others.Count > 0 || !Comparer.Equals(Selected!, node))
            _selectionVersion++;
        Selected = node;
        HasSelection = true;
        _others.Clear();
        SetAnchor(node);
    }

    private void SetAnchor(TNode node)
    {
        _anchor = node;
        _hasAnchor = true;
    }

    /// <summary>Forgets the nodes added to the selection whose rows no longer show.</summary>
    private void KeepOthersShown()
    {
        if (_others.Count == 0)
            return;
        var shown = new HashSet<TNode>(Comparer);
        foreach (var row in Rows)
        {
            if (!row.IsPlaceholder && _others.Contains(row.Node))
                shown.Add(row.Node);
        }
        if (shown.Count == _others.Count)
            return;
        _others.IntersectWith(shown);
        _selectionVersion++;
    }

    /// <summary>The row of the node <see cref="ScrollIntoView"/> asked for, once, when it shows; else -1.</summary>
    internal int TakeScrollRequest()
    {
        if (!_hasScrollNode) return -1;
        if (_scrollMissingAt == _rowsVersion) return -1;
        var index = IndexOf(_scrollNode!);
        if (index < 0)
        {
            _scrollMissingAt = _rowsVersion;
            return -1;
        }
        _hasScrollNode = false;
        _scrollNode = default;
        return index;
    }

    private void RowsChanged() => _rowsVersion++;

    private void CollectAncestors(int index)
    {
        var depth = Rows[index].Depth;
        for (var i = index - 1; i >= 0 && depth > 0; i--)
        {
            if (Rows[i].Depth >= depth) continue;
            depth = Rows[i].Depth;
            _ancestors.Add(Rows[i].Node);
        }
    }

    internal void Expand(int index, ITreeModel<TNode> model)
    {
        var row = Rows[index];
        if (row.IsPlaceholder) return;
        _expanded.Add(row.Node);
        if (!model.HasChildren(row.Node)) return;
        _scratch.Clear();
        AppendChildren(_scratch, row.Node, row.Depth + 1, model);
        Rows.InsertRange(index + 1, _scratch);
        if (_selectedIndex > index)
            _selectedIndex += _scratch.Count;
        _scratch.Clear();
        RowsChanged();
    }

    /// <summary>Collapses the row at <paramref name="index"/>; a selection inside stays selected, hidden.</summary>
    internal void Collapse(int index)
    {
        var row = Rows[index];
        if (row.IsPlaceholder) return;
        _expanded.Remove(row.Node);
        var selected = SelectedIndex;
        var end = index + 1;
        while (end < Rows.Count && Rows[end].Depth > row.Depth)
            end++;
        if (_others.Count > 0)
        {
            for (var i = index + 1; i < end; i++)
            {
                if (!Rows[i].IsPlaceholder && _others.Remove(Rows[i].Node))
                    _selectionVersion++;
            }
        }
        Rows.RemoveRange(index + 1, end - index - 1);
        RowsChanged();

        if (selected > index && selected < end)
        {
            _selectedIndex = -1;
            return;
        }
        if (selected >= end)
            _selectedIndex = selected - (end - index - 1);
    }

    internal int ParentIndex(int index)
    {
        var depth = Rows[index].Depth;
        for (var i = index - 1; i >= 0; i--)
        {
            if (Rows[i].Depth < depth)
                return i;
        }
        return -1;
    }

    private int IndexOf(TNode node)
    {
        for (var i = 0; i < Rows.Count; i++)
        {
            if (Rows[i].IsPlaceholder)
                continue;
            if (Comparer.Equals(Rows[i].Node, node))
                return i;
        }
        return -1;
    }

    /// <summary>The row nearest <paramref name="index"/> that shows a node, stepping by
    /// <paramref name="step"/>, then back the other way; -1 when no row does.</summary>
    internal int NodeRowNear(int index, int step)
    {
        for (var i = index; i >= 0 && i < Rows.Count; i += step)
        {
            if (!Rows[i].IsPlaceholder)
                return i;
        }
        for (var i = index - step; i >= 0 && i < Rows.Count; i -= step)
        {
            if (!Rows[i].IsPlaceholder)
                return i;
        }
        return -1;
    }

    private void Append(List<FlatRow> into, IReadOnlyList<TNode> nodes, int depth, ITreeModel<TNode> model)
    {
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            into.Add(new FlatRow(node, depth));
            if (_expanded.Contains(node) && model.HasChildren(node))
                AppendChildren(into, node, depth + 1, model);
        }
    }

    private void AppendChildren(List<FlatRow> into, TNode parent, int depth, ITreeModel<TNode> model)
    {
        var children = model.GetChildren(parent);
        if (children.PlaceholderRow is TreeRow placeholder)
        {
            into.Add(new FlatRow(parent, depth, placeholder));
            return;
        }
        Append(into, children.Nodes, depth, model);
    }
}
