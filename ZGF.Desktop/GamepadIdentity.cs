using System.Globalization;

namespace ZGF.Desktop;

/// <summary>A USB (or Bluetooth) device's vendor and product ids, as the SDL-style GUID of a pad carries them.</summary>
public readonly record struct HardwareId(ushort Vendor, ushort Product)
{
    public override string ToString() => $"{Vendor:x4}:{Product:x4}";
}

/// <summary>What a pad's SDL-style GUID says of its hardware: its vendor and product ids, that it is an XInput pad
/// (Windows, which names no ids), or nothing (a GUID made from the pad's name, or one that is not a GUID at all).</summary>
public abstract record GamepadHardware
{
    private GamepadHardware() { }

    /// <summary>The pad's vendor and product ids.</summary>
    public sealed record Ids(HardwareId Id) : GamepadHardware;

    /// <summary>A pad read through XInput, which presents an Xbox controller's buttons whatever is in hand, and names
    /// no ids: a Steam virtual pad on Windows reads the same.</summary>
    public sealed record XInput : GamepadHardware
    {
        public static readonly XInput Instance = new();
    }

    /// <summary>Nothing can be told of the hardware.</summary>
    public sealed record Unknown : GamepadHardware
    {
        public static readonly Unknown Instance = new();
    }

    /// <summary>The hardware <paramref name="guid"/> names, read as SDL reads its joystick GUIDs: 32 hex digits, 16 bytes
    /// of little-endian 16-bit words, the bus first; words 2 and 4 the vendor and product when words 3 and 5 are zero,
    /// which a GUID made from a name never has. GLFW's XInput GUIDs start with "xinput" in ASCII. Total: anything else,
    /// null included, is <see cref="Unknown"/>, as is a vendor id of 0.</summary>
    public static GamepadHardware Parse(string? guid)
    {
        if (guid == null || guid.Length != 32) return Unknown.Instance;
        Span<ushort> words = stackalloc ushort[8];
        for (var i = 0; i < 8; i++)
        {
            if (!byte.TryParse(guid.AsSpan(i * 4, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var low)) return Unknown.Instance;
            if (!byte.TryParse(guid.AsSpan(i * 4 + 2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var high)) return Unknown.Instance;
            words[i] = (ushort)(low | (high << 8));
        }
        if (guid.StartsWith(XInputPrefix, StringComparison.OrdinalIgnoreCase))
            return XInput.Instance;
        if (words[3] != 0 || words[5] != 0 || words[2] == 0)
            return Unknown.Instance;
        return new Ids(new HardwareId(words[2], words[4]));
    }

    /// <summary>"xinput" in ASCII, as hex.</summary>
    private const string XInputPrefix = "78696e707574";
}

/// <summary>Whose pad it is, for prompts that look like its buttons, told by its vendor id.</summary>
public enum GamepadFamily
{
    /// <summary>Nothing can be told of the hardware.</summary>
    Unknown,

    /// <summary>A vendor none of the others is: a pad of another maker, laid out as an Xbox controller by its mapping.</summary>
    Generic,

    /// <summary>Microsoft (045e), or any XInput pad.</summary>
    Xbox,

    /// <summary>Sony (054c).</summary>
    PlayStation,

    /// <summary>Nintendo (057e).</summary>
    Nintendo,

    /// <summary>Valve's own hardware (28de): the Steam Deck's controls or a Steam Controller.</summary>
    Steam,

    /// <summary>Steam Input's virtual pad (28de:11ff), which Steam presents in place of the pad in hand, whatever it
    /// is: it says nothing of that pad.</summary>
    SteamVirtual,
}

/// <summary>A connected pad as GLFW names it: <paramref name="Name"/>, its mapping's name, and <paramref name="Guid"/>,
/// its SDL-style GUID, from which <see cref="Hardware"/> and <see cref="Family"/> are read once.</summary>
public sealed record GamepadIdentity(string Name, string Guid)
{
    public const ushort MicrosoftVendor = 0x045e;
    public const ushort SonyVendor = 0x054c;
    public const ushort NintendoVendor = 0x057e;
    public const ushort ValveVendor = 0x28de;

    /// <summary>Steam Input's virtual gamepad.</summary>
    public const ushort SteamVirtualProduct = 0x11ff;

    /// <summary>The Steam Deck's built-in controls.</summary>
    public const ushort SteamDeckProduct = 0x1205;

    /// <summary>A pad named nothing, whose hardware is unknown: what a test or a script connects by default.</summary>
    public static readonly GamepadIdentity Anonymous = new("", "");

    public GamepadHardware Hardware { get; } = GamepadHardware.Parse(Guid);

    public GamepadFamily Family => FamilyOf(Hardware);

    /// <summary>Whether this is the Steam Deck's own controls (28de:1205).</summary>
    public bool IsSteamDeck => Hardware is GamepadHardware.Ids ids && ids.Id == new HardwareId(ValveVendor, SteamDeckProduct);

    public static GamepadFamily FamilyOf(GamepadHardware hardware) => hardware switch
    {
        GamepadHardware.Ids ids => FamilyOf(ids.Id),
        GamepadHardware.XInput => GamepadFamily.Xbox,
        GamepadHardware.Unknown => GamepadFamily.Unknown,
        _ => throw new ArgumentOutOfRangeException(nameof(hardware), hardware, "Not a kind of pad hardware."),
    };

    public static GamepadFamily FamilyOf(HardwareId id) => id.Vendor switch
    {
        MicrosoftVendor => GamepadFamily.Xbox,
        SonyVendor => GamepadFamily.PlayStation,
        NintendoVendor => GamepadFamily.Nintendo,
        ValveVendor => id.Product == SteamVirtualProduct ? GamepadFamily.SteamVirtual : GamepadFamily.Steam,
        _ => GamepadFamily.Generic,
    };

    /// <summary>An identity from a GUID made of <paramref name="id"/>, laid out as GLFW makes one on Linux and macOS
    /// (USB bus): for tests and scripts.</summary>
    public static GamepadIdentity Of(string name, HardwareId id) =>
        new(name, $"03000000{id.Vendor & 0xff:x2}{id.Vendor >> 8:x2}0000{id.Product & 0xff:x2}{id.Product >> 8:x2}000000000000");
}

/// <summary>A pad as GLFW's joystick <paramref name="Slot"/> holds it, which no other pad connected at the same time
/// holds: two pads alike have the same identity, but never the same slot.</summary>
public readonly record struct ConnectedGamepad(int Slot, GamepadIdentity Identity);

/// <summary>One connected pad read at one moment.</summary>
public readonly record struct GamepadReading(ConnectedGamepad Pad, GamepadState State);

/// <summary>Which pads count, and what they hold together.</summary>
public static class GamepadReadings
{
    /// <summary>Whether <paramref name="pad"/> counts among <paramref name="all"/>: every pad does, except Valve's own
    /// hardware (the Deck's controls, a Steam Controller) while a Steam virtual pad is connected, as Steam Input then
    /// reads that hardware itself and presents it as the virtual pad, so the same press would come twice. A Valve pad
    /// with no virtual pad (Steam not running, or the shortcut's configuration giving it raw) counts.</summary>
    public static bool Counts(ConnectedGamepad pad, IReadOnlyList<GamepadReading> all)
    {
        if (pad.Identity.Family != GamepadFamily.Steam) return true;
        foreach (var reading in all)
        {
            if (reading.Pad.Identity.Family == GamepadFamily.SteamVirtual)
                return false;
        }
        return true;
    }

    /// <summary>The pads that count (<see cref="Counts"/>) merged into one; <see cref="GamepadState.Disconnected"/>
    /// while none does.</summary>
    public static GamepadState Merged(IReadOnlyList<GamepadReading> all)
    {
        var merged = GamepadState.Disconnected;
        foreach (var reading in all)
        {
            if (Counts(reading.Pad, all))
                merged = merged.MergedWith(reading.State);
        }
        return merged;
    }
}
