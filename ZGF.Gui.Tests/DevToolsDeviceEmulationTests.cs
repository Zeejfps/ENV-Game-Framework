using System.Text;
using System.Text.Json;

namespace ZGF.Gui.Tests;

public sealed class DevToolsDeviceEmulationTests
{
    private static readonly WebDeviceEmulation Phone = new() { Kind = WebDeviceKind.AndroidPhone, ScreenWidth = 390, ScreenHeight = 844 };
    private static readonly WebDeviceEmulation TabletOnItsSide = new() { Kind = WebDeviceKind.AndroidTablet, ScreenWidth = 1180, ScreenHeight = 820 };

    private readonly DevToolsDeviceEmulation _emulation = new("150.0.7339.80");

    private sealed record Sent(int Id, string Method, string? Session, JsonElement Params);

    private static List<Sent> Read(IReadOnlyList<byte[]> messages) => messages.Select(message =>
    {
        var root = JsonDocument.Parse(message).RootElement;
        var session = root.TryGetProperty("sessionId", out var id) ? id.GetString() : null;
        return new Sent(root.GetProperty("id").GetInt32(), root.GetProperty("method").GetString()!, session, root.GetProperty("params"));
    }).ToList();

    private static byte[] Attached(string session, bool waiting = true) => Encoding.UTF8.GetBytes(
        """{"method":"Target.attachedToTarget","params":{"sessionId":""" + JsonSerializer.Serialize(session)
        + ""","targetInfo":{"type":"iframe"},"waitingForDebugger":""" + (waiting ? "true" : "false") + "}}");

    [Fact]
    public void The_desktop_asked_for_first_sends_nothing()
    {
        Assert.Empty(_emulation.Set(null));
    }

    [Fact]
    public void A_phone_attaches_the_pages_frames_first_then_tells_the_page_of_the_phone_but_not_its_screen()
    {
        var sent = Read(_emulation.Set(Phone));

        Assert.Equal(["Target.setAutoAttach", "Emulation.setUserAgentOverride", "Emulation.setTouchEmulationEnabled",
            "Emulation.setEmitTouchEventsForMouse"], sent.Select(s => s.Method));
        Assert.All(sent, s => Assert.Null(s.Session));
        Assert.Equal(sent.Count, sent.Select(s => s.Id).Distinct().Count());

        var attach = sent[0].Params;
        Assert.True(attach.GetProperty("autoAttach").GetBoolean());
        Assert.False(attach.GetProperty("waitForDebuggerOnStart").GetBoolean());
        Assert.True(attach.GetProperty("flatten").GetBoolean());

        var agent = sent[1].Params;
        Assert.Equal("Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/150.0.0.0 Mobile Safari/537.36",
            agent.GetProperty("userAgent").GetString());
        var hints = agent.GetProperty("userAgentMetadata");
        Assert.Equal("Android", hints.GetProperty("platform").GetString());
        Assert.True(hints.GetProperty("mobile").GetBoolean());
        Assert.Equal("150", hints.GetProperty("brands")[0].GetProperty("version").GetString());

        Assert.Equal(5, sent[2].Params.GetProperty("maxTouchPoints").GetInt32());
        Assert.Equal("mobile", sent[3].Params.GetProperty("configuration").GetString());
        // The protocol's device metrics leave an off-screen view drawing nothing; the embedding gives the screen.
        Assert.Equal(Phone, _emulation.Device);
    }

    [Fact]
    public void A_tablet_says_no_mobile()
    {
        var sent = Read(_emulation.Set(TabletOnItsSide));

        var agent = sent.Single(s => s.Method == "Emulation.setUserAgentOverride").Params;
        Assert.DoesNotContain("Mobile", agent.GetProperty("userAgent").GetString());
        Assert.False(agent.GetProperty("userAgentMetadata").GetProperty("mobile").GetBoolean());
    }

    [Fact]
    public void A_frame_attached_as_it_starts_gets_the_device_and_attaching_of_its_own_then_runs()
    {
        _emulation.Set(Phone);

        var sent = Read(_emulation.Heard(Attached("frame-1")));

        Assert.Equal(["Target.setAutoAttach", "Emulation.setUserAgentOverride", "Emulation.setTouchEmulationEnabled",
            "Runtime.runIfWaitingForDebugger"], sent.Select(s => s.Method));
        Assert.All(sent, s => Assert.Equal("frame-1", s.Session));
    }

    [Fact]
    public void A_frame_not_held_is_not_let_run()
    {
        _emulation.Set(Phone);

        var sent = Read(_emulation.Heard(Attached("frame-1", waiting: false)));

        Assert.DoesNotContain(sent, s => s.Method == "Runtime.runIfWaitingForDebugger");
    }

    [Fact]
    public void A_new_device_reaches_the_page_and_every_frame_attached_but_not_one_detached()
    {
        _emulation.Set(Phone);
        _emulation.Heard(Attached("frame-1"));
        _emulation.Heard(Attached("frame-2"));
        _emulation.Heard(Encoding.UTF8.GetBytes("""{"method":"Target.detachedFromTarget","params":{"sessionId":"frame-2"}}"""));

        var sent = Read(_emulation.Set(TabletOnItsSide));

        Assert.DoesNotContain(sent, s => s.Method == "Target.setAutoAttach" && s.Session == null);
        Assert.Equal([null, "frame-1"], sent.Where(s => s.Method == "Emulation.setUserAgentOverride").Select(s => s.Session));
        Assert.DoesNotContain(sent, s => s.Session == "frame-2");
    }

    [Fact]
    public void The_desktop_again_takes_every_override_off()
    {
        _emulation.Set(Phone);
        _emulation.Heard(Attached("frame-1"));

        var sent = Read(_emulation.Set(null));

        Assert.Equal(["Emulation.setUserAgentOverride", "Emulation.setTouchEmulationEnabled", "Emulation.setEmitTouchEventsForMouse",
            "Emulation.setUserAgentOverride", "Emulation.setTouchEmulationEnabled"], sent.Select(s => s.Method));
        Assert.Null(_emulation.Device);
        Assert.All(sent.Where(s => s.Method == "Emulation.setUserAgentOverride"), s => Assert.Equal("", s.Params.GetProperty("userAgent").GetString()));
        Assert.All(sent.Where(s => s.Method == "Emulation.setTouchEmulationEnabled"), s => Assert.False(s.Params.GetProperty("enabled").GetBoolean()));
    }

    [Fact]
    public void The_same_device_again_sends_nothing()
    {
        _emulation.Set(Phone);

        Assert.Empty(_emulation.Set(Phone with { }));
    }

    [Fact]
    public void A_frame_attached_while_the_desktop_is_told_just_runs()
    {
        _emulation.Set(Phone);
        _emulation.Set(null);

        var sent = Read(_emulation.Heard(Attached("frame-1")));

        Assert.Equal(["Target.setAutoAttach", "Emulation.setUserAgentOverride", "Emulation.setTouchEmulationEnabled",
            "Runtime.runIfWaitingForDebugger"], sent.Select(s => s.Method));
        Assert.Equal("", sent[1].Params.GetProperty("userAgent").GetString());
    }

    [Theory]
    [InlineData("""{"id":3,"result":{}}""")]
    [InlineData("""{"method":"Target.attachedToTarget","params":{}}""")]
    [InlineData("""{"method":"Target.attachedToTarget" """)]
    [InlineData("""{"method":"Target.targetCreated","params":{"sessionId":"x"}}""")]
    public void Other_messages_and_broken_ones_send_nothing(string message)
    {
        _emulation.Set(Phone);

        Assert.Empty(_emulation.Heard(Encoding.UTF8.GetBytes(message)));
    }

    [Fact]
    public void A_version_that_isnt_chromiums_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new DevToolsDeviceEmulation("beta"));
    }
}
