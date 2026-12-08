using System.Text.Json;

namespace ZGF.Gui;

/// <summary>
/// Puts the device of <see cref="IWebView.Emulate"/> on a page through the Chrome DevTools Protocol, which Chromium's
/// embeddings (CEF, WebView2) speak: the messages to send as the device changes (<see cref="Set"/>) and as frames of the
/// page start (<see cref="Heard"/>), and nothing to do with any engine's API. A frame of another origin runs in a target
/// of its own, which takes no override set on the page's, so once a device is first asked for, every frame's target is
/// attached as it is made (<c>Target.setAutoAttach</c>, flattened), before its document commits, and gets the device
/// then: the first script of a game in a cross-origin frame reads it. Frames aren't held as they start (waiting for the
/// debugger): in CEF, a cross-origin frame held and let run as it was attached still never loaded. The
/// page's own target takes the mouse's touches, which reach its frames; every target takes the user agent and touch. The
/// device's screen is the embedding's to give its pages (<see cref="Device"/>). Messages are UTF-8 JSON, each with an id of its own; their results are not needed. Used on one thread.
/// </summary>
public sealed class DevToolsDeviceEmulation
{
    /// <summary>The model and Android version the user agent's client hints name; the user agent string itself carries
    /// neither, as Chrome's reduced one doesn't.</summary>
    private const string PhoneModel = "Pixel 7";
    private const string TabletModel = "Pixel Tablet";
    private const string AndroidVersion = "14.0.0";
    private const int TouchPoints = 5;

    private readonly string _major;
    private readonly string _full;
    private readonly HashSet<string> _frames = new(StringComparer.Ordinal);
    private WebDeviceEmulation? _device;
    private bool _attaching;
    private int _nextId = 1;

    /// <summary>For an engine of Chromium <paramref name="engineVersion"/>, its full version (<c>150.0.7339.80</c>), which
    /// the user agent and its client hints name.</summary>
    public DevToolsDeviceEmulation(string engineVersion)
    {
        var dot = engineVersion.IndexOf('.');
        var major = dot < 0 ? engineVersion : engineVersion[..dot];
        if (major.Length == 0 || !major.All(char.IsAsciiDigit))
            throw new ArgumentException($"Not a Chromium version: '{engineVersion}'.", nameof(engineVersion));
        _major = major;
        _full = engineVersion;
    }

    /// <summary>The device the page is told of now; null while it is the desktop.</summary>
    public WebDeviceEmulation? Device => _device;

    /// <summary>The messages that put <paramref name="device"/> on the page and every frame attached, or take the last
    /// one off (null): the first time a device is asked for, attaching its frames first. None while no device was ever
    /// asked for, or it is the one on already.</summary>
    public IReadOnlyList<byte[]> Set(WebDeviceEmulation? device)
    {
        var messages = new List<byte[]>();
        if (device == _device)
            return messages;
        _device = device;
        if (!_attaching)
        {
            _attaching = true;
            messages.Add(AutoAttach(null));
        }
        Page(messages);
        foreach (var frame in _frames)
            Frame(messages, frame);
        return messages;
    }

    /// <summary>Follows <paramref name="message"/>, one the page's DevTools sent: a frame's target attached as it starts
    /// gets the device and the attaching of its own frames, then runs; one detached is forgotten. Returns what to send;
    /// none for any other message.</summary>
    public IReadOnlyList<byte[]> Heard(ReadOnlySpan<byte> message)
    {
        // Most of what arrives is results of what was sent, read no further; a big one is never parsed.
        if (message.IndexOf("\"Target."u8) < 0)
            return [];
        string? method;
        string? session;
        bool waiting;
        // The edge: the engine's own message, read for the two events this follows and nothing else.
        try
        {
            using var document = JsonDocument.Parse(message.ToArray());
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("method", out var named) || named.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("params", out var parameters) || parameters.ValueKind != JsonValueKind.Object
                || !parameters.TryGetProperty("sessionId", out var id) || id.ValueKind != JsonValueKind.String)
                return [];
            method = named.GetString();
            session = id.GetString();
            waiting = parameters.TryGetProperty("waitingForDebugger", out var held) && held.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return [];
        }
        if (session == null)
            return [];
        switch (method)
        {
            case "Target.attachedToTarget":
                _frames.Add(session);
                var messages = new List<byte[]> { AutoAttach(session) };
                Frame(messages, session);
                if (waiting)
                    messages.Add(Message("Runtime.runIfWaitingForDebugger", session, static _ => { }));
                return messages;
            case "Target.detachedFromTarget":
                _frames.Remove(session);
                return [];
            default:
                return [];
        }
    }

    /// <summary>The page's own target: what every frame takes, then the mouse's touches, which reach its frames, or
    /// each taken off. The screen isn't told here: the protocol's device metrics leave an off-screen view drawing nothing,
    /// so the embedding tells its pages of the device's screen itself, as the screen it draws on.</summary>
    private void Page(List<byte[]> messages)
    {
        Frame(messages, null);
        if (_device == null)
        {
            messages.Add(Message("Emulation.setEmitTouchEventsForMouse", null, static w => w.WriteBoolean("enabled", false)));
            return;
        }
        messages.Add(Message("Emulation.setEmitTouchEventsForMouse", null, static w =>
        {
            w.WriteBoolean("enabled", true);
            w.WriteString("configuration", "mobile");
        }));
    }

    /// <summary>What every target takes, the page's (<paramref name="session"/> null) or a frame's: the user agent and
    /// touch, or each taken off.</summary>
    private void Frame(List<byte[]> messages, string? session)
    {
        var device = _device;
        if (device == null)
        {
            // An empty user agent is none: the engine's own again.
            messages.Add(Message("Emulation.setUserAgentOverride", session, static w => w.WriteString("userAgent", "")));
            messages.Add(Message("Emulation.setTouchEmulationEnabled", session, static w => w.WriteBoolean("enabled", false)));
            return;
        }
        var phone = device.Kind switch
        {
            WebDeviceKind.AndroidPhone => true,
            WebDeviceKind.AndroidTablet => false,
            _ => throw new ArgumentOutOfRangeException(nameof(device), device.Kind, null),
        };
        messages.Add(Message("Emulation.setUserAgentOverride", session, w =>
        {
            w.WriteString("userAgent", UserAgent(phone));
            w.WriteString("platform", "Linux armv8l");
            w.WriteStartObject("userAgentMetadata");
            w.WriteStartArray("brands");
            Brand(w, "Chromium", _major);
            Brand(w, "Not-A.Brand", "24");
            w.WriteEndArray();
            w.WriteStartArray("fullVersionList");
            Brand(w, "Chromium", _full);
            Brand(w, "Not-A.Brand", "24.0.0.0");
            w.WriteEndArray();
            w.WriteString("fullVersion", _full);
            w.WriteString("platform", "Android");
            w.WriteString("platformVersion", AndroidVersion);
            w.WriteString("architecture", "");
            w.WriteString("model", phone ? PhoneModel : TabletModel);
            w.WriteBoolean("mobile", phone);
            w.WriteEndObject();
        }));
        messages.Add(Message("Emulation.setTouchEmulationEnabled", session, static w =>
        {
            w.WriteBoolean("enabled", true);
            w.WriteNumber("maxTouchPoints", TouchPoints);
        }));
    }

    /// <summary>Android Chrome's reduced user agent for the engine's major version: a phone's says <c>Mobile</c>, a
    /// tablet's doesn't.</summary>
    public string UserAgent(bool phone) =>
        $"Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{_major}.0.0.0 {(phone ? "Mobile " : "")}Safari/537.36";

    private static void Brand(Utf8JsonWriter w, string brand, string version)
    {
        w.WriteStartObject();
        w.WriteString("brand", brand);
        w.WriteString("version", version);
        w.WriteEndObject();
    }

    /// <summary>Attaches the frames <paramref name="session"/>'s target makes (the page's when null) as each is made,
    /// without holding them.</summary>
    private byte[] AutoAttach(string? session) => Message("Target.setAutoAttach", session, static w =>
    {
        w.WriteBoolean("autoAttach", true);
        w.WriteBoolean("waitForDebuggerOnStart", false);
        w.WriteBoolean("flatten", true);
    });

    private byte[] Message(string method, string? session, Action<Utf8JsonWriter> parameters)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("id", _nextId++);
            w.WriteString("method", method);
            if (session != null)
                w.WriteString("sessionId", session);
            w.WriteStartObject("params");
            parameters(w);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return stream.ToArray();
    }
}
