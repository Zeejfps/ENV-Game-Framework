using ZGF.Desktop;
using ZGF.Geometry;
using ZGF.Gui;
using ZGF.KeyboardModule;

namespace ZGF.Gui.Immediate.Widgets;

/// <summary>One key event sent to a page, as <see cref="IWebView.SendKey"/> takes it.</summary>
public readonly record struct WebKeyEvent(WebKeyEventKind Kind, int WindowsKeyCode, int NativeKeyCode, char Character, WebInputModifiers Modifiers);

/// <summary>
/// What an on-screen keyboard typing in place into a web page sends it (<see cref="TextEdit"/>s), as the page's own keyboard
/// events, through the engine's key input, so they reach the element focused in any frame, a cross-origin one included: a key pressed goes down and up, Enter also typing a line's
/// end, as a real one does; text typed is each character typed, a letter, digit or space also going down and up as its
/// key, so a page listening for <c>keydown</c> rather than for text hears it too. Pure: <see cref="WebPage.Type"/> sends them.
/// </summary>
public static class WebTyping
{
    /// <summary>The page's key events for <paramref name="edits"/>, in order. A hardware keyboard still types through the
    /// on-screen one, which hands on each key pressed in a frame and then the text they typed: where there is text, a press
    /// that could have typed it (any key but those that never type, and with no Ctrl, Alt or Super) is not sent, its text
    /// being sent as the key that types it, so a page listening for <c>keydown</c> hears it once, a digit of the number pad
    /// included; a press that typed nothing, as with no text beside it, is sent as it is. The on-screen keyboard itself sends
    /// what it types as text and presses only keys that type nothing.</summary>
    public static IReadOnlyList<WebKeyEvent> KeysOf(IReadOnlyList<TextEdit> edits)
    {
        var keys = new List<WebKeyEvent>(edits.Count * 3);
        var typed = edits.Any(edit => edit is TextEdit.Type);
        foreach (var edit in edits)
            Add(keys, edit, typed);
        return keys;
    }

    /// <summary>The page's key events for <paramref name="edit"/> alone, in order.</summary>
    public static IReadOnlyList<WebKeyEvent> KeysOf(TextEdit edit) => KeysOf([edit]);

    private static void Add(List<WebKeyEvent> keys, TextEdit edit, bool hasText)
    {
        switch (edit)
        {
            case TextEdit.Press press:
            {
                var stroke = press.Stroke;
                if (hasText && MayType(stroke))
                    break;
                var modifiers = ModifiersOf(stroke.Modifiers);
                Press(keys, stroke.Key, modifiers, stroke.Key is KeyboardKey.Enter or KeyboardKey.NumpadEnter ? '\r' : '\0');
                break;
            }
            case TextEdit.Type typed:
                foreach (var c in typed.Text)
                {
                    var key = KeyOf(c);
                    if (key == null)
                        keys.Add(new WebKeyEvent(WebKeyEventKind.Char, c, c, c, WebInputModifiers.None));
                    else
                        Press(keys, key.Value, char.IsAsciiLetterUpper(c) ? WebInputModifiers.Shift : WebInputModifiers.None, c);
                }
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(edit), edit, null);
        }
    }

    /// <summary>Whether <paramref name="stroke"/> could have typed text: any key but one that never types, with no Ctrl, Alt or
    /// Super, which would make it a shortcut.</summary>
    private static bool MayType(KeyStroke stroke)
    {
        if ((stroke.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Super)) != 0)
            return false;
        var key = stroke.Key;
        return key is not (KeyboardKey.Unknown or KeyboardKey.Escape or KeyboardKey.Backspace or KeyboardKey.UpArrow or KeyboardKey.LeftArrow
            or KeyboardKey.RightArrow or KeyboardKey.DownArrow or KeyboardKey.Enter or KeyboardKey.NumpadEnter or KeyboardKey.Tab
            or KeyboardKey.Insert or KeyboardKey.Delete or KeyboardKey.Home or KeyboardKey.End or KeyboardKey.PageUp or KeyboardKey.PageDown
            or KeyboardKey.CapsLock or KeyboardKey.ScrollLock or KeyboardKey.NumLock or KeyboardKey.PrintScreen or KeyboardKey.Pause
            or KeyboardKey.Menu or >= KeyboardKey.F1 and <= KeyboardKey.F25 or >= KeyboardKey.LeftShift and <= KeyboardKey.RightSuper);
    }

    /// <summary><paramref name="key"/> down, typing <paramref name="typed"/> when it is not '\0', and up.</summary>
    private static void Press(List<WebKeyEvent> keys, KeyboardKey key, WebInputModifiers modifiers, char typed)
    {
        var code = WebKeys.VirtualKeyOf(key);
        var native = WebKeys.NativeKeyCodeOf(key);
        keys.Add(new WebKeyEvent(WebKeyEventKind.RawKeyDown, code, native, '\0', modifiers));
        if (typed != '\0')
            keys.Add(new WebKeyEvent(WebKeyEventKind.Char, typed, typed, typed, modifiers));
        keys.Add(new WebKeyEvent(WebKeyEventKind.KeyUp, code, native, '\0', modifiers));
    }

    /// <summary>The key that types <paramref name="c"/> on any keyboard: a letter of either case, a digit or a space; null
    /// for anything else, which is typed as text alone.</summary>
    private static KeyboardKey? KeyOf(char c)
    {
        if (char.IsAsciiLetterLower(c))
            return KeyboardKey.A + (c - 'a');
        if (char.IsAsciiLetterUpper(c))
            return KeyboardKey.A + (c - 'A');
        if (char.IsAsciiDigit(c))
            return KeyboardKey.Alpha0 + (c - '0');
        return c == ' ' ? KeyboardKey.Space : null;
    }

    /// <summary><paramref name="edits"/> without Enter pressed, with Shift or not, so they never submit a form.</summary>
    public static IReadOnlyList<TextEdit> WithoutEnter(IReadOnlyList<TextEdit> edits) =>
        edits.Where(edit => !(edit is TextEdit.Press press && press.Stroke.Key is KeyboardKey.Enter or KeyboardKey.NumpadEnter)).ToList();

    private static WebInputModifiers ModifiersOf(KeyModifiers held) =>
        ((held & KeyModifiers.Shift) != 0 ? WebInputModifiers.Shift : WebInputModifiers.None)
        | ((held & KeyModifiers.Control) != 0 ? WebInputModifiers.Control : WebInputModifiers.None)
        | ((held & KeyModifiers.Alt) != 0 ? WebInputModifiers.Alt : WebInputModifiers.None);
}

public static partial class UiWidgets
{
    /// <summary>
    /// An on-screen keyboard (<see cref="Ui.TextEntry"/>) typing into <paramref name="page"/>, into whatever element has focus
    /// in it, in any frame, through the page's own key input (<see cref="WebPage.Type"/>): begun the first frame it is called
    /// for <paramref name="id"/>, for a field of no text the app knows (the page's), laid out at <paramref name="field"/>, which
    /// the keyboard keeps from covering where it can (an empty rect where it is not known). It edits in place; Steam's
    /// keyboard that replaces a field's text has nothing to give a page and ends at once. Where <paramref name="enterSubmits"/>
    /// is false, Enter is never sent, a line break or the keyboard's Done included, so closing it never submits a form, as a
    /// payment's. Call it every frame while the keyboard should be up, before the page is drawn; true while it is, false once it
    /// has ended (closed, or it could not begin). Entry owns the input from the frame it begins: focus leaves the page at once,
    /// so what a hardware keyboard sends that frame reaches the page once, through the entry, not also straight from the page's
    /// element. While it is up, the right stick scrolls the page at <paramref name="scrollAt"/>, in the page's points, where it
    /// is given (<see cref="Ui.TextEntryScroll"/>), to bring a field the keyboard covers above it.
    /// </summary>
    public static bool TypeIntoPage(this Ui ui, string id, WebPage page, UiRect field, TextEntryKind kind = TextEntryKind.SingleLine,
        bool enterSubmits = true, PointF? scrollAt = null)
    {
        var fieldId = ui.GetId(id);
        if (!ui.HoldsTextEntry(fieldId))
        {
            var request = new TextEntryRequest(fieldId, field, kind, "", new TextEntrySelection(0, 0), null, ui.TextLanguage);
            if (!ui.BeginTextEntry(request))
                return false;
            ui.ClearFocus();
        }
        if (scrollAt != null)
            WebPagePad.Scroll(ui, page, scrollAt.Value, ui.TextEntryScroll);
        switch (ui.TakeTextEntry(fieldId))
        {
            case TextEntryStep.Typing typing:
                page.Type(enterSubmits ? typing.Edits : WebTyping.WithoutEnter(typing.Edits));
                return true;
            case TextEntryStep.Dismissed dismissed:
                page.Type(enterSubmits ? dismissed.Edits : WebTyping.WithoutEnter(dismissed.Edits));
                return false;
            case null:
            case TextEntryStep.Waiting:
            case TextEntryStep.Submitted:
            case TextEntryStep.Cancelled:
                ui.EndTextEntry();
                return false;
            default:
                throw new InvalidOperationException("The keyboard said something unknown.");
        }
    }
}
