using ZGF.Desktop;

namespace ZGF.Gui.Immediate;

/// <summary>Pads a test or a script connects, changes and unplugs, read as the host reads real ones. The pad changed
/// without a slot is the first connected, or, with none, one plugged into slot 0 with no identity
/// (<see cref="GamepadIdentity.Anonymous"/>).</summary>
internal sealed class ScriptedGamepads
{
    private readonly List<GamepadReading> _pads = new();

    public IReadOnlyList<GamepadReading> Readings => _pads;

    /// <summary>Plugs in a pad of <paramref name="identity"/> at <paramref name="slot"/>, at rest, replacing whatever
    /// was there.</summary>
    public void Connect(int slot, GamepadIdentity identity)
    {
        Disconnect(slot);
        var index = 0;
        while (index < _pads.Count && _pads[index].Pad.Slot < slot)
            index++;
        _pads.Insert(index, new GamepadReading(new ConnectedGamepad(slot, identity), GamepadState.Connected()));
    }

    /// <summary>The pad at <paramref name="slot"/> changes as <paramref name="change"/> says; a state no longer
    /// connected unplugs it. A slot with nothing in it gets a pad with no identity first.</summary>
    public void Change(int slot, Func<GamepadState, GamepadState> change)
    {
        var index = IndexOf(slot);
        if (index < 0)
        {
            Connect(slot, GamepadIdentity.Anonymous);
            index = IndexOf(slot);
        }
        var reading = _pads[index];
        var state = change(reading.State);
        if (state.IsConnected)
            _pads[index] = reading with { State = state };
        else
            _pads.RemoveAt(index);
    }

    /// <summary>The first pad connected changes, or a pad with no identity at slot 0 when none is.</summary>
    public void Change(Func<GamepadState, GamepadState> change) => Change(_pads.Count > 0 ? _pads[0].Pad.Slot : 0, change);

    public void Disconnect(int slot)
    {
        var index = IndexOf(slot);
        if (index >= 0)
            _pads.RemoveAt(index);
    }

    public void DisconnectAll() => _pads.Clear();

    private int IndexOf(int slot)
    {
        for (var i = 0; i < _pads.Count; i++)
        {
            if (_pads[i].Pad.Slot == slot)
                return i;
        }
        return -1;
    }
}
