using ZGF.Desktop;
using ZGF.Gui.Immediate.Testing;

namespace ZGF.Gui.Immediate.Tests;

public sealed class GamepadIdentityTests
{
    private static readonly GamepadIdentity Xbox = new("Xbox Series Controller", "030000005e040000130b000005050000");
    private static readonly GamepadIdentity DualSense = new("PS5 Controller", "030000004c050000e60c000011810000");
    private static readonly GamepadIdentity Deck = new("Steam Deck", "03000000de2800000512000011010000");
    private static readonly GamepadIdentity SteamVirtual = new("Steam Virtual Gamepad", "03000000de280000ff11000001000000");

    [Theory]
    [InlineData("030000005e040000130b000005050000", 0x045e, 0x0b13)]
    [InlineData("050000007e0500000920000001800000", 0x057e, 0x2009)]
    [InlineData("03000000de2800000512000011010000", 0x28de, 0x1205)]
    [InlineData("03000000c82d00000160000000000000", 0x2dc8, 0x6001)]
    public void A_guid_with_ids_names_its_vendor_and_product(string guid, int vendor, int product)
    {
        var hardware = GamepadHardware.Parse(guid);

        Assert.Equal(new GamepadHardware.Ids(new HardwareId((ushort)vendor, (ushort)product)), hardware);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a guid")]
    [InlineData("030000005e040000130b00000505000")]
    [InlineData("zz0000005e040000130b000005050000")]
    // A GUID GLFW made from a DirectInput pad's name on Windows: bus 05, then the name's bytes.
    [InlineData("05000000576972656c65737320436f00")]
    // No vendor.
    [InlineData("03000000000000000000000000000000")]
    public void Anything_else_is_unknown(string? guid)
    {
        Assert.Equal(GamepadHardware.Unknown.Instance, GamepadHardware.Parse(guid));
        Assert.Equal(GamepadFamily.Unknown, new GamepadIdentity("", guid ?? "").Family);
    }

    [Fact]
    public void An_xinput_guid_is_an_xbox_pad_with_no_ids()
    {
        var pad = new GamepadIdentity("XInput Controller", "78696e70757401000000000000000000");

        Assert.Equal(GamepadHardware.XInput.Instance, pad.Hardware);
        Assert.Equal(GamepadFamily.Xbox, pad.Family);
    }

    [Theory]
    [InlineData(0x045e, 0x02ea, GamepadFamily.Xbox)]
    [InlineData(0x054c, 0x0ce6, GamepadFamily.PlayStation)]
    [InlineData(0x057e, 0x2009, GamepadFamily.Nintendo)]
    [InlineData(0x28de, 0x1205, GamepadFamily.Steam)]
    [InlineData(0x28de, 0x1102, GamepadFamily.Steam)]
    [InlineData(0x28de, 0x11ff, GamepadFamily.SteamVirtual)]
    [InlineData(0x2dc8, 0x6001, GamepadFamily.Generic)]
    public void The_family_is_the_vendors(int vendor, int product, GamepadFamily family)
    {
        var id = new HardwareId((ushort)vendor, (ushort)product);

        Assert.Equal(family, GamepadIdentity.Of("pad", id).Family);
        Assert.Equal(new GamepadHardware.Ids(id), GamepadIdentity.Of("pad", id).Hardware);
    }

    [Fact]
    public void Only_the_decks_own_controls_are_the_deck()
    {
        Assert.True(Deck.IsSteamDeck);
        Assert.False(SteamVirtual.IsSteamDeck);
        Assert.False(GamepadIdentity.Of("Steam Controller", new HardwareId(0x28de, 0x1102)).IsSteamDeck);
    }

    [Fact]
    public void Valve_hardware_does_not_count_while_steams_virtual_pad_is_connected()
    {
        var deckPad = new ConnectedGamepad(0, Deck);
        var virtualPad = new ConnectedGamepad(1, SteamVirtual);
        var a = GamepadState.Connected(GamepadButtons.Of(GamepadButton.A));
        var b = GamepadState.Connected(GamepadButtons.Of(GamepadButton.B));

        IReadOnlyList<GamepadReading> both = [new(deckPad, a), new(virtualPad, b)];
        Assert.False(GamepadReadings.Counts(deckPad, both));
        Assert.True(GamepadReadings.Counts(virtualPad, both));
        Assert.Equal(GamepadButtons.Of(GamepadButton.B), GamepadReadings.Merged(both).Held);

        IReadOnlyList<GamepadReading> deckAlone = [new(deckPad, a)];
        Assert.True(GamepadReadings.Counts(deckPad, deckAlone));
        Assert.Equal(GamepadButtons.Of(GamepadButton.A), GamepadReadings.Merged(deckAlone).Held);
    }

    [Fact]
    public void Other_pads_count_beside_steams_virtual_pad()
    {
        var xbox = new ConnectedGamepad(0, Xbox);
        IReadOnlyList<GamepadReading> pads = [new(xbox, GamepadState.Connected()), new(new ConnectedGamepad(1, SteamVirtual), GamepadState.Connected())];

        Assert.True(GamepadReadings.Counts(xbox, pads));
    }

    private static UiFrames NewFrames() => new(new DefaultUiState(), body: static _ => { }) { FrameTime = 1f / 60f };

    [Fact]
    public void The_active_pad_is_the_first_connected_until_another_is_used_and_is_carried_across_frames()
    {
        var frames = NewFrames();
        Assert.Null(frames.Frame(ui => ui.Input.ActiveGamepad));

        frames.ConnectGamepad(0, Xbox).ConnectGamepad(1, DualSense).Frame();
        Assert.Equal(new ConnectedGamepad(0, Xbox), frames.Frame(ui => ui.Input.ActiveGamepad));
        Assert.Equal([new ConnectedGamepad(0, Xbox), new ConnectedGamepad(1, DualSense)], frames.Frame(ui => ui.Input.Gamepads));

        frames.TapGamepad(1, GamepadButton.A).Frame();
        Assert.Equal(new ConnectedGamepad(1, DualSense), frames.Frame(ui => ui.Input.ActiveGamepad));
        frames.Frame(10);
        Assert.Equal(new ConnectedGamepad(1, DualSense), frames.Frame(ui => ui.Input.ActiveGamepad));

        frames.MoveGamepadStick(0, GamepadStick.Right, 0f, 0.6f).Frame();
        Assert.Equal(new ConnectedGamepad(0, Xbox), frames.Frame(ui => ui.Input.ActiveGamepad));
    }

    [Fact]
    public void A_pad_held_does_not_take_over_until_it_engages_something_new()
    {
        var frames = NewFrames();
        frames.ConnectGamepad(0, Xbox).ConnectGamepad(1, DualSense).PressGamepad(0, GamepadButton.A).Frame();
        frames.TapGamepad(1, GamepadButton.B).Frame();
        Assert.Equal(new ConnectedGamepad(1, DualSense), frames.Frame(ui => ui.Input.ActiveGamepad));

        frames.Frame(5);
        Assert.Equal(new ConnectedGamepad(1, DualSense), frames.Frame(ui => ui.Input.ActiveGamepad));
    }

    [Fact]
    public void The_active_pad_unplugged_gives_way_to_the_first_left()
    {
        var frames = NewFrames();
        frames.ConnectGamepad(0, Xbox).ConnectGamepad(1, DualSense).TapGamepad(1, GamepadButton.A).Frame();

        frames.DisconnectGamepad(1).Frame();
        Assert.Equal(new ConnectedGamepad(0, Xbox), frames.Frame(ui => ui.Input.ActiveGamepad));

        frames.DisconnectGamepad(0).Frame();
        Assert.Null(frames.Frame(ui => ui.Input.ActiveGamepad));
        Assert.Empty(frames.Frame(ui => ui.Input.Gamepads));
    }

    [Fact]
    public void Under_steam_input_the_decks_own_controls_are_neither_listed_nor_pressed_twice()
    {
        var presses = 0;
        var frames = new UiFrames(new DefaultUiState(), body: ui =>
        {
            foreach (var stroke in ui.Input.Gamepad)
            {
                if (stroke.Button == GamepadButton.A && !stroke.IsRepeat) presses++;
            }
        }) { FrameTime = 1f / 60f };
        frames.ConnectGamepad(0, Deck).ConnectGamepad(1, SteamVirtual).Frame();
        Assert.Equal([new ConnectedGamepad(1, SteamVirtual)], frames.Frame(ui => ui.Input.Gamepads));

        // Steam reads the Deck's A and presents it on the virtual pad: both show it held.
        frames.PressGamepad(0, GamepadButton.A).PressGamepad(1, GamepadButton.A).Frame();
        frames.ReleaseGamepad(0, GamepadButton.A).ReleaseGamepad(1, GamepadButton.A).Frame();

        Assert.Equal(1, presses);
        Assert.Equal(new ConnectedGamepad(1, SteamVirtual), frames.Frame(ui => ui.Input.ActiveGamepad));
    }

    [Fact]
    public void Without_steams_virtual_pad_the_decks_own_controls_count()
    {
        var frames = NewFrames();
        frames.ConnectGamepad(0, Deck).TapGamepad(0, GamepadButton.A).Frame();

        Assert.Equal(new ConnectedGamepad(0, Deck), frames.Frame(ui => ui.Input.ActiveGamepad));
    }
}
