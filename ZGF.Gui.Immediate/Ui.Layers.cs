namespace ZGF.Gui.Immediate;

public abstract partial class Ui
{
    private const int ModalZ = 500_000;
    private const int ModalZStep = 10_000;

    private enum InputBlock : byte
    {
        None,
        Keys,
        All,
    }

    /// <summary>A layer recorded this frame: a modal's keeps the pointer from everything outside it, but for one
    /// <paramref name="Inset"/> from the window's top, which leaves the pointer to what is above it there, as it
    /// covers the rest.</summary>
    private readonly record struct LayerEntry(int Id, bool Modal, bool Inset = false);

    private readonly record struct SavedFocus(int Layer, int Focused, FocusText Text);

    private List<LayerEntry> _layers = new();
    private List<LayerEntry> _previousLayers = new();
    private readonly List<InputBlock> _blockAbove = new();
    private readonly Stack<int> _openLayers = new();

    /// <summary>The ids of the layers open now, innermost on top, beside <see cref="_openLayers"/>'s ranks.</summary>
    private readonly Stack<int> _openLayerIds = new();

    /// <summary>The id of the layer being recorded into: the innermost open, or 0 outside every layer.</summary>
    private int RecordingLayer => _openLayerIds.Count > 0 ? _openLayerIds.Peek() : 0;

    /// <summary>The id of this frame's topmost layer as recorded so far: the last begun, or 0 with none.</summary>
    private int TopmostLayerRecorded => _layers.Count > 0 ? _layers[^1].Id : 0;
    private readonly List<SavedFocus> _savedFocus = new();
    private readonly UiInput _keyless = new();
    private readonly UiInput _inert = new();
    private InputBlock _block;
    private int _modalCount;

    /// <summary>
    /// Opens an input layer — a menu, a popup that takes keys. While it is the topmost layer, keys
    /// and text reach only what is recorded inside it, so <see cref="Input"/> elsewhere has none.
    /// Keyboard focus is put aside when it opens and given back when it stops being recorded,
    /// unless something else took focus meanwhile. Layers stack in the order they are recorded.
    /// </summary>
    public Scope Layer(int id)
    {
        BeginLayer(id, false);
        return BeginScope(ScopeKind.Layer);
    }

    /// <summary>
    /// A modal <see cref="Layer"/>: an element covering the whole window above everything recorded
    /// outside it, hit-testable as <paramref name="id"/>, laid out by <paramref name="box"/> (give it
    /// a backdrop color and center its content with <see cref="Box.AlignX"/>/<see cref="Box.AlignY"/>).
    /// While it is the topmost layer, everything outside it also sees no pointer, buttons or wheel.
    /// From <paramref name="top"/> points down, it leaves what is above it, such as a bar across the
    /// window's top, in sight and taking the pointer, though keys still reach only the modal.
    /// </summary>
    public Scope Modal(int id, Box box = default, float top = 0f)
    {
        top = Math.Clamp(top, 0f, Height);
        BeginLayer(id, true, inset: top > 0f);
        var layer = BeginScope(ScopeKind.Layer);
        var e = Describe(id, box with { Width = Sizing.Fixed(Width), Height = Sizing.Fixed(Height - top) }, null, null);
        e.Parent = 0;
        e.Floating = true;
        e.OffsetY = top;
        e.Z = ModalZ + _modalCount++ * ModalZStep;
        NoteModal(Push(e));
        BeginScope(ScopeKind.Element);
        return layer;
    }

    /// <summary>
    /// An element covering the whole window above everything recorded outside it, as a <see cref="Modal"/>'s does,
    /// laid out by <paramref name="box"/>, that takes no pointer input and is no layer: the pointer, keys and focus
    /// all go on to what is under it. For a modal on its way out, still shown as it fades.
    /// </summary>
    public Scope Overlay(Box box = default)
    {
        var e = Describe(0, box with { Width = Sizing.Fixed(Width), Height = Sizing.Fixed(Height) }, null, null);
        e.Parent = 0;
        e.Floating = true;
        e.PassThrough = true;
        e.Z = ModalZ + _modalCount++ * ModalZStep;
        Push(e);
        return BeginScope(ScopeKind.Element);
    }

    /// <summary>Whether the modal or popup with <paramref name="id"/> was not open last frame: true on the frame
    /// it opens, for it to animate in from then.</summary>
    public bool OpenedThisFrame(int id) => IndexOfLayer(_previousLayers, id) < 0;

    /// <summary>True while the pointer is over the element with <paramref name="id"/> and nothing
    /// above it, even while another element holds the pointer — for picking on release after a drag.</summary>
    public bool IsPointerOver(int id) => id != 0 && _hovered == id;

    private void BeginLayer(int id, bool modal, bool inset = false)
    {
        _layers.Add(new LayerEntry(id, modal, inset));
        var rank = IndexOfLayer(_previousLayers, id);
        if (rank < 0)
        {
            _savedFocus.Add(new SavedFocus(id, _focused, _focusText));
            _focused = 0;
            rank = int.MaxValue;
        }
        _openLayers.Push(rank);
        _openLayerIds.Push(id);
        _block = BlockAbove(rank);
        NoteLayerBegun();
    }

    private void EndLayer()
    {
        _openLayers.Pop();
        _openLayerIds.Pop();
        NoteLayerEnded();
        _block = BlockAbove(_openLayers.Count > 0 ? _openLayers.Peek() : -1);
    }

    private InputBlock BlockAbove(int rank) => rank == int.MaxValue ? InputBlock.None : _blockAbove[rank + 1];

    private void BeginLayers(UiInput input)
    {
        (_layers, _previousLayers) = (_previousLayers, _layers);
        _layers.Clear();
        _openLayers.Clear();
        _openLayerIds.Clear();
        _modalCount = 0;

        _blockAbove.Clear();
        for (var i = 0; i <= _previousLayers.Count; i++)
            _blockAbove.Add(InputBlock.None);
        for (var k = _previousLayers.Count - 1; k >= 0; k--)
        {
            var layer = _previousLayers[k];
            var own = layer.Modal && !layer.Inset ? InputBlock.All : InputBlock.Keys;
            _blockAbove[k] = own > _blockAbove[k + 1] ? own : _blockAbove[k + 1];
        }
        _block = _blockAbove[0];

        _keyless.CopyPointerFrom(input);
        _inert.CopyInertFrom(input);
    }

    private void EndLayers()
    {
        for (var i = _savedFocus.Count - 1; i >= 0; i--)
        {
            var saved = _savedFocus[i];
            if (IndexOfLayer(_layers, saved.Layer) >= 0) continue;
            _savedFocus.RemoveAt(i);
            // Focus given since to a stop still recorded, as in a layer opened as this one closed, stays where it is.
            if (_focusClaimed || IndexOfStop(_focused) >= 0) continue;
            _focused = saved.Focused;
            _focusText = saved.Text;
        }
    }

    private bool LayersChanged()
    {
        if (_layers.Count != _previousLayers.Count) return true;
        for (var i = 0; i < _layers.Count; i++)
        {
            if (_layers[i].Id != _previousLayers[i].Id)
                return true;
        }
        return false;
    }

    private static int IndexOfLayer(List<LayerEntry> layers, int id)
    {
        for (var i = 0; i < layers.Count; i++)
        {
            if (layers[i].Id == id)
                return i;
        }
        return -1;
    }
}
