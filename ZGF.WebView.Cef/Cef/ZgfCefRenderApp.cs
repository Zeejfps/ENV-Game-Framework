using Xilium.CefGlue;

namespace ZGF.WebView.Cef;

/// <summary>
/// The <see cref="CefApp"/> that runs inside CEF's render process — i.e. inside the
/// <c>zgf-cef-helper</c> subprocess, into which this file is linked as shared source. It installs the
/// renderer half of the JS↔C# bridge: a <c>window.zgf</c> object whose <c>postMessage(string)</c>
/// hops to the browser process (page → C#), and an <c>onmessage</c> slot the browser process calls
/// back into (C# → page).
/// <para>Self-contained on purpose (only CefGlue types) so the helper never drags in the rest of
/// ZGF.WebView.Cef.</para>
/// </summary>
public sealed class ZgfCefRenderApp : CefApp
{
    /// <summary>Process message the page's <c>window.zgf.postMessage</c> sends to the browser process.</summary>
    public const string QueryMessage = "zgf_query";

    /// <summary>Key of the browser's extra info listing the scripts run before each document's own.</summary>
    public const string DocumentStartScriptsKey = "zgf_document_start_scripts";

    /// <summary>Key of the browser's extra info listing the scripts run before each frame's own, subframes included.</summary>
    public const string FrameStartScriptsKey = "zgf_frame_start_scripts";

    /// <summary>Process message each frame sends the browser process as focus moves within it: the frame's identifier,
    /// whether what gained focus takes text, whether it takes several lines, when it moved (a
    /// <see cref="System.Diagnostics.Stopwatch"/> timestamp, as text), and, for the top frame alone, its bounds in device pixels
    /// (x, y, width, height).</summary>
    public const string FocusMessage = "zgf_focus";

    /// <summary>The switch the browser process gives each process it starts, naming the app's own schemes
    /// (<see cref="CustomSchemes"/>), comma-separated, as every process must register the same ones.</summary>
    public const string SchemesSwitch = "zgf-schemes";

    private readonly ZgfRenderProcessHandler _renderProcessHandler = new();
    private readonly IReadOnlyList<string> _schemes;

    /// <summary>The render-process app, registering <paramref name="schemes"/>, the ones the browser process named.</summary>
    public ZgfCefRenderApp(IReadOnlyList<string> schemes)
    {
        _schemes = schemes;
    }

    protected override CefRenderProcessHandler GetRenderProcessHandler() => _renderProcessHandler;

    protected override void OnRegisterCustomSchemes(CefSchemeRegistrar registrar) => CustomSchemes.Register(registrar, _schemes);

    private sealed class ZgfRenderProcessHandler : CefRenderProcessHandler
    {
        private readonly Dictionary<int, string[]> _documentStartScripts = new();
        private readonly Dictionary<int, string[]> _frameStartScripts = new();

        protected override void OnBrowserCreated(CefBrowser browser, CefDictionaryValue? extraInfo)
        {
            if (extraInfo == null)
                return;
            _documentStartScripts[browser.Identifier] = Read(extraInfo.GetList(DocumentStartScriptsKey));
            _frameStartScripts[browser.Identifier] = Read(extraInfo.GetList(FrameStartScriptsKey));
        }

        private static string[] Read(ICefListValue? list)
        {
            if (list == null)
                return [];
            var scripts = new string[list.Count];
            for (var i = 0; i < scripts.Length; i++)
                scripts[i] = list.GetString(i);
            return scripts;
        }

        protected override void OnBrowserDestroyed(CefBrowser browser)
        {
            _documentStartScripts.Remove(browser.Identifier);
            _frameStartScripts.Remove(browser.Identifier);
        }

        // Called in the process rendering the frame focus moved in, so a cross-origin frame running in a process of its own
        // reports from there; each report says which frame it is and when focus moved, on the clock every process of the
        // machine shares, as reports from two processes can cross.
        protected override void OnFocusedNodeChanged(CefBrowser browser, CefFrame frame, CefDomNode node)
        {
            var at = System.Diagnostics.Stopwatch.GetTimestamp();
            if (frame == null)
                return;
            using var message = CefProcessMessage.Create(FocusMessage);
            var list = message.Arguments;
            if (list == null)
                return;
            list.SetString(0, frame.IdentifierText);
            if (node == null || !node.IsEditable)
            {
                list.SetBool(1, false);
                list.SetBool(2, false);
            }
            else
            {
                list.SetBool(1, true);
                list.SetBool(2, string.Equals(node.ElementTagName, "TEXTAREA", StringComparison.OrdinalIgnoreCase));
                if (frame.IsMain)
                {
                    var bounds = node.GetElementBounds();
                    list.SetInt(4, bounds.X);
                    list.SetInt(5, bounds.Y);
                    list.SetInt(6, bounds.Width);
                    list.SetInt(7, bounds.Height);
                }
            }
            list.SetString(3, at.ToString(System.Globalization.CultureInfo.InvariantCulture));
            frame.SendProcessMessage(CefProcessId.Browser, message);
        }

        protected override void OnContextCreated(CefBrowser browser, CefFrame frame, CefV8Context context)
        {
            // A subframe runs the frame scripts alone: it has no bridge, and the document scripts are the top frame's.
            if (!frame.IsMain)
            {
                Run(browser, _frameStartScripts, frame, context);
                return;
            }
            var global = context.GetGlobal();
            var zgf = CefV8Value.CreateObject(null, null);
            zgf.SetValue("postMessage",
                CefV8Value.CreateFunction("postMessage", new PostMessageHandler()),
                CefV8PropertyAttribute.None);
            // The page assigns window.zgf.onmessage = fn; the browser process calls it via injected JS.
            zgf.SetValue("onmessage", CefV8Value.CreateNull(), CefV8PropertyAttribute.None);
            global.SetValue("zgf", zgf, CefV8PropertyAttribute.None);
            Run(browser, _frameStartScripts, frame, context);
            Run(browser, _documentStartScripts, frame, context);
        }

        private static void Run(CefBrowser browser, Dictionary<int, string[]> scriptsOf, CefFrame frame, CefV8Context context)
        {
            if (!scriptsOf.TryGetValue(browser.Identifier, out var scripts))
                return;
            foreach (var script in scripts)
                context.TryEval(script, frame.Url, 1, out _, out _);
        }
    }

    private sealed class PostMessageHandler : CefV8Handler
    {
        protected override bool Execute(
            string name, CefV8Value obj, CefV8Value[] arguments,
            out CefV8Value returnValue, out string exception)
        {
            returnValue = CefV8Value.CreateUndefined();
            exception = null!;

            if (arguments.Length >= 1 && arguments[0].IsString)
            {
                var context = CefV8Context.GetCurrentContext();
                var frame = context.GetFrame();
                using var message = CefProcessMessage.Create(QueryMessage);
                // A message made by Create holds an argument list; only one made over shared memory has none.
                var list = message.Arguments;
                if (list != null)
                {
                    list.SetString(0, arguments[0].GetStringValue());
                    frame.SendProcessMessage(CefProcessId.Browser, message);
                }
            }

            return true;
        }
    }
}

/// <summary>The app's own schemes, registered alike in every process, as CEF requires: standard, so an address has an origin
/// of its own; secure, so its page is a secure context; and open to CORS and <c>fetch</c>, as <c>https</c> is.</summary>
public static class CustomSchemes
{
    private const CefSchemeOptions Options =
        CefSchemeOptions.Standard | CefSchemeOptions.Secure | CefSchemeOptions.CorsEnabled | CefSchemeOptions.FetchEnabled;

    /// <summary>Registers each of <paramref name="schemes"/>.</summary>
    public static void Register(CefSchemeRegistrar registrar, IReadOnlyList<string> schemes)
    {
        foreach (var scheme in schemes)
            registrar.AddCustomScheme(scheme, Options);
    }

    /// <summary>Whether <paramref name="scheme"/> is a name a scheme can have, in lower case: a letter, then letters, digits,
    /// <c>+</c>, <c>-</c> and <c>.</c>.</summary>
    public static bool IsValid(string scheme)
    {
        if (scheme.Length == 0 || scheme[0] is < 'a' or > 'z')
            return false;
        foreach (var c in scheme)
        {
            if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '+' or '-' or '.'))
                return false;
        }
        return true;
    }

    /// <summary>The schemes the switch's <paramref name="value"/> names; those that aren't valid names are left out.</summary>
    public static IReadOnlyList<string> Parse(string? value) =>
        string.IsNullOrEmpty(value) ? [] : value.Split(',').Where(IsValid).ToArray();
}
