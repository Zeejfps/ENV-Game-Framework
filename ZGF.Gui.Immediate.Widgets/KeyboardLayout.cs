namespace ZGF.Gui.Immediate.Widgets;

/// <summary>Which keys a <see cref="BuiltInKeyboard"/> shows: its letters, its numbers and symbols, or accented letters
/// and the punctuation of the languages that use them.</summary>
public enum KeyboardLayer
{
    Letters,
    Symbols,
    Accents,
}

/// <summary>What a key of a <see cref="BuiltInKeyboard"/> does when pressed.</summary>
public abstract record KeyAction
{
    private KeyAction()
    {
    }

    /// <summary>Types <see cref="Text"/>, in capitals while shifted.</summary>
    public sealed record Character(string Text) : KeyAction;

    /// <summary>Deletes the character before the caret, or the selection.</summary>
    public sealed record Backspace : KeyAction
    {
        public static Backspace Key { get; } = new();

        private Backspace()
        {
        }
    }

    /// <summary>Shifts the next letter typed; pressed again, every letter, until pressed a third time.</summary>
    public sealed record Shift : KeyAction
    {
        public static Shift Key { get; } = new();

        private Shift()
        {
        }
    }

    /// <summary>Types a space.</summary>
    public sealed record Space : KeyAction
    {
        public static Space Key { get; } = new();

        private Space()
        {
        }
    }

    /// <summary>Moves the caret a character back, or forward when <see cref="Forward"/>.</summary>
    public sealed record Caret(bool Forward) : KeyAction;

    /// <summary>Submits a line and closes the keyboard, or breaks the line in several.</summary>
    public sealed record Done : KeyAction
    {
        public static Done Key { get; } = new();

        private Done()
        {
        }
    }

    /// <summary>Shows <see cref="Layer"/>'s keys in place of these.</summary>
    public sealed record ToLayer(KeyboardLayer Layer) : KeyAction;
}

/// <summary>A key of a <see cref="BuiltInKeyboard"/>: what it does, and how many units wide it is, of the 11 every row
/// is.</summary>
public readonly record struct KeyCap(KeyAction Action, int Width);

/// <summary>
/// The keys of a <see cref="BuiltInKeyboard"/> for a language, by layer: five rows of 11 units each, the same shape in
/// every layer, so focus stays where it was when the layer changes. English is QWERTY; Spanish is QWERTY with Ñ beside
/// L, as on a Spanish keyboard. Accents are their own layer in both, with ¿ and ¡.
/// </summary>
public sealed record KeyboardLayout(string Language, IReadOnlyList<KeyCap[]> Letters, IReadOnlyList<KeyCap[]> Symbols,
    IReadOnlyList<KeyCap[]> Accents)
{
    /// <summary>How many units wide every row is.</summary>
    public const int RowUnits = 11;

    // Before the layouts, which are made from them as the type is initialized.
    private static readonly KeyCap BackspaceKey = new(KeyAction.Backspace.Key, 1);
    private static readonly KeyCap ShiftKey = new(KeyAction.Shift.Key, 1);
    private static readonly KeyCap DoneKey = new(KeyAction.Done.Key, 1);

    public IReadOnlyList<KeyCap[]> Rows(KeyboardLayer layer) => layer switch
    {
        KeyboardLayer.Letters => Letters,
        KeyboardLayer.Symbols => Symbols,
        KeyboardLayer.Accents => Accents,
        _ => throw new ArgumentOutOfRangeException(nameof(layer), layer, "Not a keyboard layer."),
    };

    public static KeyboardLayout English { get; } = Make("en", "'");

    public static KeyboardLayout Spanish { get; } = Make("es", "ñ");

    /// <summary>The layout for the BCP 47 tag <paramref name="language"/>: Spanish for any Spanish, else English.</summary>
    public static KeyboardLayout For(string? language)
    {
        if (language != null && (language.Equals("es", StringComparison.OrdinalIgnoreCase)
                                 || language.StartsWith("es-", StringComparison.OrdinalIgnoreCase)))
            return Spanish;
        return English;
    }

    private static KeyboardLayout Make(string language, string besideL) => new(language,
        [
            [..Chars("1234567890"), BackspaceKey],
            [..Chars("qwertyuiop-")],
            [..Chars("asdfghjkl" + besideL), DoneKey],
            [ShiftKey, ..Chars("zxcvbnm,.?")],
            Bottom(KeyboardLayer.Symbols, KeyboardLayer.Accents),
        ],
        [
            [..Chars("1234567890"), BackspaceKey],
            [..Chars("!@#$%^&*()_")],
            [..Chars("-+=/\\:;\"'~"), DoneKey],
            [..Chars("[]{}<>|`€£°")],
            Bottom(KeyboardLayer.Letters, KeyboardLayer.Accents),
        ],
        [
            [..Chars("1234567890"), BackspaceKey],
            [..Chars("áéíóúüñçàèì")],
            [..Chars("âêîôûäëïöò"), DoneKey],
            [ShiftKey, ..Chars("ãõœæøå¿¡«»")],
            Bottom(KeyboardLayer.Letters, KeyboardLayer.Symbols),
        ]);

    private static KeyCap[] Bottom(KeyboardLayer first, KeyboardLayer second) =>
    [
        new(new KeyAction.ToLayer(first), 2),
        new(new KeyAction.ToLayer(second), 2),
        new(KeyAction.Space.Key, 5),
        new(new KeyAction.Caret(Forward: false), 1),
        new(new KeyAction.Caret(Forward: true), 1),
    ];

    private static IEnumerable<KeyCap> Chars(string chars)
    {
        foreach (var c in chars)
            yield return new KeyCap(new KeyAction.Character(c.ToString()), 1);
    }
}
