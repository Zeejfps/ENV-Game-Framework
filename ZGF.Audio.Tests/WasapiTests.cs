using System.Runtime.InteropServices;
using ZGF.Audio.Output.Wasapi;
using static ZGF.Audio.Output.Wasapi.WasapiNative;

namespace ZGF.Audio.Tests;

/// <summary>The WASAPI output's protocol, against <see cref="FakeWasapi"/>: what it calls and in what order, on which
/// thread, what it makes of each answer, and what it renders when the device wakes it.</summary>
public class WasapiTests
{
    private const string OutputThread = "zgf-audio-wasapi";

    private sealed class WasapiRig : IDisposable
    {
        public WasapiRig(FakeWasapi fake, TimeSpan? answerWait = null, TimeSpan? teardownWait = null,
            AudioEngineOptions? options = null)
        {
            Fake = fake;
            Engine = AudioEngine.Stepped(options ?? new AudioEngineOptions(),
                new WasapiOutputs(fake, answerWait ?? TimeSpan.FromSeconds(2), teardownWait ?? TimeSpan.FromSeconds(2)));
        }

        public FakeWasapi Fake { get; }

        public AudioEngine Engine { get; }

        public void Settle()
        {
            Engine.Update();
            Engine.Step();
            Engine.Step();
            Engine.Update();
        }

        public void SettleUntil(Func<bool> done)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Settle();
            while (!done())
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), "It didn't happen within 2 s.");
                Thread.Sleep(5);
                Settle();
            }
        }

        public float[] Pull(int frames, int chunk = 256)
        {
            Engine.Update();
            var all = new List<float>();
            for (var at = 0; at < frames; at += chunk)
            {
                Engine.Step();
                all.AddRange(Fake.Pull(Math.Min(chunk, frames - at)));
            }

            Engine.Step();
            Engine.Update();
            return all.ToArray();
        }

        public Voice Play(AudioSource source)
        {
            return Assert.IsType<PlayResult.Started>(Engine.Play(source)).Voice;
        }

        public void Dispose() => Engine.Dispose();
    }

    private static AudioSource Constant(int frames, float value, int rate = 48_000)
    {
        var samples = new float[frames * 2];
        Array.Fill(samples, value);
        return Wav.Open(Wav.Float32(rate, 2, samples));
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void It_opens_the_default_device_at_its_mix_rate_on_its_own_thread_and_says_its_name_and_latency()
    {
        using var rig = new WasapiRig(new FakeWasapi
        {
            MixRate = 44_100, BufferFrames = 441, StreamLatency = 100_000, ClockPerSecond = 352_800, Name = "Desk Speakers",
        });
        rig.Play(Constant(44_100, 0.5f, 44_100));
        rig.Settle();
        var running = Assert.IsType<AudioOutputState.Running>(rig.Engine.Output);
        Assert.Equal("Desk Speakers", running.Device);
        Assert.Equal(44_100, running.Rate.Hertz);
        // Its buffer (441 frames) and the stream's latency (10 ms).
        Assert.Equal(TimeSpan.FromMilliseconds(20), running.Latency);
        Assert.Equal(
            ["Enter", "Raise", "Enumerator", "Listen", "Default", "Name", "Client", "MixRate", "Initialize 44100",
             "BufferSize", "SetEvent", "RenderClient", "Clock", "Silence 441", "Start"],
            rig.Fake.Log);
        Assert.All(rig.Fake.Threads, name => Assert.Equal(OutputThread, name));
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(384_000u)]
    public void A_mix_rate_it_cant_mix_at_is_48_kHz_which_Windows_converts(uint rate)
    {
        using var rig = new WasapiRig(new FakeWasapi { MixRate = rate });
        rig.Play(Constant(4800, 0.5f));
        rig.Settle();
        Assert.Equal(48_000, Assert.IsType<AudioOutputState.Running>(rig.Engine.Output).Rate.Hertz);
        Assert.Contains("Initialize 48000", rig.Fake.Log);
    }

    [Fact]
    public void No_default_device_is_no_device_and_lets_go_of_what_it_made_on_its_thread()
    {
        using var rig = new WasapiRig(new FakeWasapi { DefaultStatus = NotFound });
        rig.Play(Constant(4800, 0.5f));
        rig.Settle();
        Assert.Equal("There's no audio output device.", Assert.IsType<AudioOutputState.NoDevice>(rig.Engine.Output).Why);
        Assert.Equal(["Enter", "Raise", "Enumerator", "Listen", "Default", "Unlisten", "Release enumerator", "Restore", "Leave"],
            rig.Fake.Log);
        Assert.All(rig.Fake.Threads, name => Assert.Equal(OutputThread, name));
    }

    [Fact]
    public void Without_COM_or_an_enumerator_there_is_no_device_and_nothing_is_left_held()
    {
        using (var rig = new WasapiRig(new FakeWasapi { EnterStatus = unchecked((int)0x80010106) }))
        {
            rig.Play(Constant(4800, 0.5f));
            rig.Settle();
            Assert.Contains("couldn't use COM (0x80010106)", Assert.IsType<AudioOutputState.NoDevice>(rig.Engine.Output).Why);
            Assert.Equal(["Enter"], rig.Fake.Log);
        }

        using (var rig = new WasapiRig(new FakeWasapi { EnumeratorStatus = unchecked((int)0x80040154) }))
        {
            rig.Play(Constant(4800, 0.5f));
            rig.Settle();
            Assert.Contains("0x80040154", Assert.IsType<AudioOutputState.NoDevice>(rig.Engine.Output).Why);
            Assert.Equal(["Enter", "Raise", "Enumerator", "Restore", "Leave"], rig.Fake.Log);
        }
    }

    [Fact]
    public void A_client_that_wont_initialize_says_why_and_is_let_go()
    {
        using var rig = new WasapiRig(new FakeWasapi { InitializeStatus = unchecked((int)0x88890008) });
        rig.Play(Constant(4800, 0.5f));
        rig.Settle();
        var none = Assert.IsType<AudioOutputState.NoDevice>(rig.Engine.Output);
        Assert.Contains("couldn't initialize (0x88890008)", none.Why);
        Assert.Equal(["Unlisten", "Release client", "Release device", "Release enumerator", "Restore", "Leave"],
            rig.Fake.Log.SkipWhile(c => c != "Unlisten"));
    }

    [Fact]
    public void Each_wake_renders_exactly_the_room_the_buffer_has_and_a_sound_plays_to_its_end()
    {
        using var rig = new WasapiRig(new FakeWasapi());
        var voice = rig.Play(Constant(4800, 0.5f));
        rig.Settle();
        var rendered = new List<float>();
        foreach (var frames in new[] { 1, 7, 333, 480, 100, 211 })
        {
            rig.Engine.Step();
            var got = rig.Fake.Pull(frames);
            Assert.Equal(frames * 2, got.Length);
            rendered.AddRange(got);
        }

        Assert.False(rig.Fake.GuardBroken);
        Assert.Equal(0.5f, rendered[2 * 1000], 4);
        for (var i = 0; i < 40; i++)
        {
            rig.Pull(480, chunk: 480);
        }

        Assert.Equal(0f, rig.Pull(480, chunk: 480)[^1]);
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
    }

    [Fact]
    public void What_is_heard_is_the_streams_clock_less_the_silence_it_began_with()
    {
        using var rig = new WasapiRig(new FakeWasapi());
        var voice = rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        rig.Pull(4096);
        // The device consumed 4,096 frames by the last wake, the first 480 of them the silence it was given to start.
        var playing = Assert.IsType<VoiceState.Playing>(rig.Engine.State(voice));
        Assert.Equal(TimeSpan.FromSeconds((4096 - 480) / 48_000.0), playing.Heard);
    }

    [Fact]
    public void A_new_default_device_reopens_and_the_sound_goes_on_from_where_it_was_heard()
    {
        using var rig = new WasapiRig(new FakeWasapi());
        var voice = rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        rig.Pull(4096);
        var before = Assert.IsType<VoiceState.Playing>(rig.Engine.State(voice)).Heard;
        rig.Fake.ChangeDefault();
        rig.Settle();
        Assert.Equal(2, rig.Fake.Log.Count(c => c == "Enumerator"));
        Assert.IsType<AudioOutputState.Running>(rig.Engine.Output);
        rig.Pull(2048);
        var after = Assert.IsType<VoiceState.Playing>(rig.Engine.State(voice)).Heard;
        Assert.InRange(after, before, before + TimeSpan.FromSeconds(2048 / 48_000.0));
    }

    [Theory]
    [InlineData(1, RoleConsole)]
    [InlineData(FlowRender, 2)]
    public void A_new_default_for_recording_or_for_another_role_changes_nothing(int flow, int role)
    {
        using var rig = new WasapiRig(new FakeWasapi());
        rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        rig.Fake.ChangeDefault(flow, role);
        rig.Settle();
        Assert.Equal(1, rig.Fake.Log.Count(c => c == "Enumerator"));
    }

    [Fact]
    public void The_device_failing_mid_stream_reopens()
    {
        using var rig = new WasapiRig(new FakeWasapi());
        rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        rig.Pull(1024);
        rig.Fake.NextPaddingStatus = DeviceInvalidated;
        rig.Fake.Wake(256);
        rig.SettleUntil(() => rig.Fake.Log.Count(c => c == "Enumerator") == 2);
        Assert.IsType<AudioOutputState.Running>(rig.Engine.Output);
        rig.Pull(1024);
    }

    [Fact]
    public void Closing_stops_unlistens_and_lets_go_in_that_order_on_its_own_thread()
    {
        using var rig = new WasapiRig(new FakeWasapi(), options: new AudioEngineOptions { IdleRelease = TimeSpan.Zero });
        var voice = rig.Play(Constant(480, 0.5f));
        rig.Settle();
        for (var i = 0; i < 20 && rig.Engine.State(voice) is not VoiceState.Ended; i++)
        {
            rig.Pull(256);
        }

        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
        rig.Settle();
        Assert.IsType<AudioOutputState.Idle>(rig.Engine.Output);
        Assert.Equal(["Signal", "Stop", "Unlisten", "Release clock", "Release render", "Release client", "Release device",
                "Release enumerator", "CloseEvent", "CloseEvent", "Restore", "Leave"],
            rig.Fake.Log.SkipWhile(c => c != "Signal"));
        Assert.All(rig.Fake.Threads, name => Assert.Equal(OutputThread, name));
    }

    [Fact]
    public void A_stop_that_never_returns_is_abandoned_and_the_engine_goes_on_to_a_fresh_stream()
    {
        using var hold = new ManualResetEventSlim();
        var fake = new FakeWasapi { HoldStop = hold };
        using var rig = new WasapiRig(fake, teardownWait: TimeSpan.FromMilliseconds(100));
        var voice = rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        rig.Pull(1024);
        fake.ChangeDefault();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        rig.Settle();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"Reopening took {clock.Elapsed}.");
        fake.HoldStop = null;
        Assert.Equal(2, fake.Log.Count(c => c == "Enumerator"));
        Assert.IsType<AudioOutputState.Running>(rig.Engine.Output);
        Assert.IsType<VoiceState.Playing>(rig.Engine.State(voice));
        hold.Set();
    }

    [Fact]
    public void An_open_that_never_answers_is_abandoned_and_lets_go_of_what_it_made_once_it_does()
    {
        using var hold = new ManualResetEventSlim();
        var fake = new FakeWasapi { HoldInitialize = hold };
        using var rig = new WasapiRig(fake, answerWait: TimeSpan.FromMilliseconds(100));
        rig.Play(Constant(48_000, 0.5f));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        rig.Settle();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"Opening took {clock.Elapsed}.");
        Assert.Contains("didn't open within 0.1 s", Assert.IsType<AudioOutputState.NoDevice>(rig.Engine.Output).Why);
        hold.Set();
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!fake.Log.Contains("Leave"))
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(2), "It never let go.");
            Thread.Sleep(5);
        }

        Assert.DoesNotContain("Start", fake.Log);
        Assert.Contains("Unlisten", fake.Log);
        Assert.Contains("Release client", fake.Log);
    }

    [Fact]
    public void A_stream_that_wont_start_is_let_go_and_tried_again_later_not_at_once()
    {
        var fake = new FakeWasapi { StartStatus = -1 };
        var time = new ManualTime();
        using var rig = new WasapiRig(fake, options: new AudioEngineOptions { Time = time });
        rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        rig.Settle();
        Assert.Contains("couldn't start (0xFFFFFFFF)", Assert.IsType<AudioOutputState.NoDevice>(rig.Engine.Output).Why);
        Assert.Equal(1, fake.Log.Count(c => c == "Enumerator"));
        Assert.Contains("Leave", fake.Log);
        Assert.DoesNotContain("Stop", fake.Log);
        fake.StartStatus = 0;
        time.Now += TimeSpan.FromSeconds(3);
        rig.Settle();
        Assert.Equal(2, fake.Log.Count(c => c == "Enumerator"));
        Assert.IsType<AudioOutputState.Running>(rig.Engine.Output);
    }

    [Fact]
    public void A_clock_standing_still_for_three_periods_is_counted_once_and_never_in_the_first_100_ms()
    {
        var fake = new FakeWasapi { ClockStill = true };
        using var rig = new WasapiRig(fake);
        rig.Play(Constant(96_000, 0.5f));
        rig.Settle();
        // 2,560 frames: 53 ms.
        rig.Pull(2560);
        rig.Settle();
        Assert.Equal(0, rig.Engine.Counters.ClockJumps);
        fake.ClockStill = false;
        rig.Pull(4096);
        fake.ClockStill = true;
        rig.Pull(4096);
        rig.Settle();
        Assert.Equal(1, rig.Engine.Counters.ClockJumps);
        fake.ClockStill = false;
        rig.Pull(1024);
        fake.ClockStill = true;
        rig.Pull(4096);
        rig.Settle();
        Assert.Equal(2, rig.Engine.Counters.ClockJumps);
        Assert.Equal(0, rig.Engine.Counters.Discontinuities);
    }

    [Fact]
    public void An_exception_in_the_mix_never_leaves_the_output_thread_it_plays_silence_and_fails_the_engine()
    {
        using var rig = new WasapiRig(new FakeWasapi());
        var voice = rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        rig.Pull(1024);
        rig.Engine.Mixer.DuringRender = () => throw new InvalidOperationException("boom");
        rig.Engine.Step();
        Assert.All(rig.Fake.Pull(256), s => Assert.Equal(0f, s));
        rig.Settle();
        Assert.Contains("boom", Assert.IsType<AudioOutputState.Failed>(rig.Engine.Output).Why);
        Assert.Contains("boom", Assert.IsType<VoiceState.Failed>(rig.Engine.State(voice)).Why);
        Assert.Contains("Leave", rig.Fake.Log);
    }

    [Fact]
    public unsafe void The_listener_answers_only_its_interfaces_counts_its_references_and_says_only_a_new_default_for_playing()
    {
        var lost = (int*)NativeMemory.AllocZeroed(sizeof(int));
        try
        {
            var listener = EndpointListener.Create(lost);
            var query = (delegate* unmanaged[Stdcall]<nint, Guid*, void**, int>)Slot(listener, 0);
            var addRef = (delegate* unmanaged[Stdcall]<nint, uint>)Slot(listener, 1);
            var release = (delegate* unmanaged[Stdcall]<nint, uint>)Slot(listener, 2);
            var defaultChanged = (delegate* unmanaged[Stdcall]<nint, int, int, char*, int>)Slot(listener, 6);

            void* found = null;
            var iid = IidMMNotificationClient;
            Assert.Equal(Ok, query(listener, &iid, &found));
            Assert.Equal(listener, (nint)found);
            iid = IidUnknown;
            Assert.Equal(Ok, query(listener, &iid, &found));
            iid = IidAudioClient;
            Assert.Equal(NoInterface, query(listener, &iid, &found));
            Assert.True(found == null);
            Assert.Equal(4u, addRef(listener));

            Assert.Equal(Ok, defaultChanged(listener, 1, RoleConsole, null));
            Assert.Equal(Ok, defaultChanged(listener, FlowRender, 1, null));
            Assert.Equal(0, *lost);
            Assert.Equal(Ok, defaultChanged(listener, FlowRender, RoleConsole, null));
            Assert.Equal(1, *lost);

            Assert.Equal(3u, release(listener));
            Assert.Equal(2u, release(listener));
            Assert.Equal(1u, release(listener));
            Assert.Equal(0u, EndpointListener.Unhold(listener));
        }
        finally
        {
            NativeMemory.Free(lost);
        }
    }
}
