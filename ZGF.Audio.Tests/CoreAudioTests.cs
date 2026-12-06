using System.Runtime.InteropServices;
using ZGF.Audio.Output.CoreAudio;
using static ZGF.Audio.Output.CoreAudio.CoreAudioNative;

namespace ZGF.Audio.Tests;

/// <summary>The Core Audio output's protocol, against <see cref="FakeCoreAudio"/>: what it calls and in what order,
/// what it makes of each answer, and its callback asked for what Core Audio may ask.</summary>
public class CoreAudioTests
{
    private sealed class CoreRig : IDisposable
    {
        public CoreRig(FakeCoreAudio fake, TimeSpan? teardownWait = null, AudioEngineOptions? options = null)
        {
            Fake = fake;
            Engine = AudioEngine.Stepped(options ?? new AudioEngineOptions(),
                new CoreAudioOutputs(fake, teardownWait ?? TimeSpan.FromSeconds(2)));
        }

        public FakeCoreAudio Fake { get; }

        public AudioEngine Engine { get; }

        public void Settle()
        {
            Engine.Update();
            Engine.Step();
            Engine.Step();
            Engine.Update();
        }

        /// <summary>Settles until <paramref name="done"/>, for what happens on the thread pool: within 2 s.</summary>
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

    [Fact]
    public void It_opens_the_default_output_at_the_devices_rate_and_says_its_name_and_latency()
    {
        using var rig = new CoreRig(new FakeCoreAudio { Rate = 44_100, Latency = 441, Name = "Desk Speakers" });
        rig.Play(Constant(44_100, 0.5f, 44_100));
        rig.Settle();
        var running = Assert.IsType<AudioOutputState.Running>(rig.Engine.Output);
        Assert.Equal("Desk Speakers", running.Device);
        Assert.Equal(44_100, running.Rate.Hertz);
        Assert.Equal(TimeSpan.FromMilliseconds(10), running.Latency);
        Assert.Equal(
            ["Listen dOut", "New", "CurrentDevice", "Listen nsrt", "Listen livn", "Listen over", "Listen fsiz", "Listen ltnc",
             "Listen saft", "NominalRate", "Name", "SetFormat 44100", "SetRenderCallback", "Initialize", "Latency", "Start"],
            rig.Fake.Log.Take(16));
        // Starting may change the buffer, so the latency is read again, off the control thread.
        rig.SettleUntil(() => rig.Fake.LatencyReads >= 2);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(384_000)]
    public void A_rate_it_cant_say_or_cant_mix_at_is_48_kHz_which_the_unit_converts(int rate)
    {
        using var rig = new CoreRig(new FakeCoreAudio { Rate = rate, RateStatus = rate == 0 ? -50 : 0 });
        rig.Play(Constant(4800, 0.5f));
        rig.Settle();
        Assert.Equal(48_000, Assert.IsType<AudioOutputState.Running>(rig.Engine.Output).Rate.Hertz);
        Assert.Contains("SetFormat 48000", rig.Fake.Log);
    }

    [Fact]
    public void No_unit_or_no_device_is_no_device_and_lets_the_unit_go()
    {
        using (var rig = new CoreRig(new FakeCoreAudio { NewStatus = -1 }))
        {
            rig.Play(Constant(4800, 0.5f));
            rig.Settle();
            Assert.IsType<AudioOutputState.NoDevice>(rig.Engine.Output);
        }

        using (var rig = new CoreRig(new FakeCoreAudio { Device = UnknownObject }))
        {
            rig.Play(Constant(4800, 0.5f));
            rig.Settle();
            Assert.IsType<AudioOutputState.NoDevice>(rig.Engine.Output);
            Assert.Contains("Dispose", rig.Fake.Log);
        }
    }

    [Fact]
    public void A_unit_that_wont_initialize_is_let_go_unlistened_and_tried_again()
    {
        using var rig = new CoreRig(new FakeCoreAudio { InitializeStatus = 0x21646576 }); // '!dev'
        rig.Play(Constant(4800, 0.5f));
        rig.Settle();
        var none = Assert.IsType<AudioOutputState.NoDevice>(rig.Engine.Output);
        Assert.Contains("'!dev'", none.Why);
        Assert.Contains("Dispose", rig.Fake.Log);
        Assert.Equal(0, rig.Fake.Listening);
    }

    [Fact]
    public void Odd_frame_counts_render_exactly_what_was_asked_and_a_sound_plays_to_its_end()
    {
        using var rig = new CoreRig(new FakeCoreAudio());
        var voice = rig.Play(Constant(4800, 0.5f));
        rig.Settle();
        var rendered = new List<float>();
        foreach (var frames in new[] { 1, 7, 333, 1000, 511, 4096 })
        {
            rig.Engine.Step();
            var got = rig.Fake.Pull(frames);
            Assert.Equal(frames * 2, got.Length);
            rendered.AddRange(got);
        }

        rig.Engine.Update();
        // Past the fade in, the sound at full; then its end, heard.
        Assert.Equal(0.5f, rendered[2 * 1000], 4);
        Assert.Equal(0f, rendered[^1]);
        rig.Pull(256);
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
    }

    [Fact]
    public void More_frames_than_the_buffer_holds_render_only_what_fits()
    {
        using var rig = new CoreRig(new FakeCoreAudio());
        rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        rig.Engine.Step();
        // The fake checks nothing past the 256 frames given was written.
        var got = rig.Fake.Pull(512, bufferFrames: 256);
        Assert.Equal(512, got.Length);
    }

    [Fact]
    public void A_buffer_not_interleaved_stereo_is_silence_and_says_so()
    {
        using var rig = new CoreRig(new FakeCoreAudio());
        rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        rig.Engine.Step();
        var (left, right) = rig.Fake.PullPlanar(256);
        Assert.All(left, s => Assert.Equal(0f, s));
        Assert.All(right, s => Assert.Equal(0f, s));
        Assert.Equal(RenderActionOutputIsSilence, rig.Fake.LastFlags & RenderActionOutputIsSilence);
    }

    [Fact]
    public void What_is_heard_runs_the_devices_latency_behind_what_was_rendered()
    {
        using var rig = new CoreRig(new FakeCoreAudio { Latency = 1000 });
        var voice = rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        rig.Pull(4096);
        // Rendered 4096 frames, the first audible at frame 0: 3096 heard by the last render's start, less its 256.
        var playing = Assert.IsType<VoiceState.Playing>(rig.Engine.State(voice));
        Assert.Equal(TimeSpan.FromSeconds((4096 - 256 - 1000) / 48_000.0), playing.Heard);
    }

    [Fact]
    public void A_new_default_device_reopens_and_the_sound_goes_on_from_where_it_was_heard()
    {
        using var rig = new CoreRig(new FakeCoreAudio());
        var voice = rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        rig.Pull(4096);
        var before = Assert.IsType<VoiceState.Playing>(rig.Engine.State(voice)).Heard;
        rig.Fake.Change(DefaultOutputDevice);
        rig.Settle();
        Assert.Equal(2, rig.Fake.Log.Count(c => c == "New"));
        Assert.Equal(7, rig.Fake.Listening);
        Assert.IsType<AudioOutputState.Running>(rig.Engine.Output);
        rig.Pull(2048);
        var after = Assert.IsType<VoiceState.Playing>(rig.Engine.State(voice)).Heard;
        Assert.InRange(after, before, before + TimeSpan.FromSeconds(2048 / 48_000.0));
    }

    [Theory]
    [InlineData(NominalSampleRate)]
    [InlineData(DeviceIsAlive)]
    public void The_device_changing_rate_or_dying_reopens(uint selector)
    {
        using var rig = new CoreRig(new FakeCoreAudio());
        rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        rig.Fake.Rate = 96_000;
        rig.Fake.Change(selector);
        rig.Settle();
        Assert.Equal(96_000, Assert.IsType<AudioOutputState.Running>(rig.Engine.Output).Rate.Hertz);
    }

    [Fact]
    public void An_overload_is_counted_as_a_gap_and_a_jump_in_sample_time_as_a_clock_jump()
    {
        using var rig = new CoreRig(new FakeCoreAudio());
        rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        rig.Pull(1024);
        rig.Fake.Change(ProcessorOverload);
        rig.Engine.Step();
        rig.Fake.Pull(256, skip: 512);
        rig.Settle();
        Assert.Equal(1, rig.Engine.Counters.Discontinuities);
        Assert.Equal(1, rig.Engine.Counters.ClockJumps);
        // Neither is a reason to reopen.
        Assert.Equal(1, rig.Fake.Log.Count(c => c == "New"));
    }

    [Fact]
    public void Closing_unlistens_stops_and_disposes_in_that_order_off_the_control_thread()
    {
        using var rig = new CoreRig(new FakeCoreAudio(), options: new AudioEngineOptions { IdleRelease = TimeSpan.Zero });
        var voice = rig.Play(Constant(480, 0.5f));
        rig.Settle();
        rig.Pull(2048);
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
        rig.Settle();
        Assert.IsType<AudioOutputState.Idle>(rig.Engine.Output);
        Assert.Equal(["Unlisten saft", "Unlisten ltnc", "Unlisten fsiz", "Unlisten over", "Unlisten livn", "Unlisten nsrt",
                "Unlisten dOut", "Stop", "Uninitialize", "Dispose"],
            rig.Fake.Log.SkipWhile(c => !c.StartsWith("Unlisten", StringComparison.Ordinal)));
        Assert.All(rig.Fake.TeardownThreads, name => Assert.Equal("zgf-audio-coreaudio-close", name));
        Assert.Equal(0, rig.Fake.Listening);
    }

    [Fact]
    public void A_stop_that_never_returns_is_abandoned_and_a_late_callback_plays_silence()
    {
        using var hold = new ManualResetEventSlim();
        var fake = new FakeCoreAudio { HoldStop = hold };
        using var rig = new CoreRig(fake, teardownWait: TimeSpan.FromMilliseconds(100));
        var voice = rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        rig.Pull(1024);
        var old = fake.Callback;
        fake.Change(DefaultOutputDevice);
        rig.Settle();
        // The engine went on to a fresh unit while the old one's stop hangs.
        Assert.Equal(2, fake.Log.Count(c => c == "New"));
        Assert.IsType<AudioOutputState.Running>(rig.Engine.Output);
        Assert.IsType<VoiceState.Playing>(rig.Engine.State(voice));

        // The old unit calls back late: its handle was kept, its gate is shut, so it plays silence.
        var current = fake.Callback;
        SetCallback(fake, old);
        var late = fake.Pull(256);
        Assert.All(late, s => Assert.Equal(0f, s));
        SetCallback(fake, current);
        hold.Set();
    }

    [Fact]
    public void A_unit_that_wont_start_is_let_go_and_tried_again_later_not_at_once()
    {
        var fake = new FakeCoreAudio { StartStatus = -1 };
        var time = new ManualTime();
        using var rig = new CoreRig(fake, options: new AudioEngineOptions { Time = time });
        rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        rig.Settle();
        Assert.Contains("couldn't start", Assert.IsType<AudioOutputState.NoDevice>(rig.Engine.Output).Why);
        Assert.Equal(1, fake.Log.Count(c => c == "New"));
        Assert.Contains("Dispose", fake.Log);
        fake.StartStatus = 0;
        time.Now += TimeSpan.FromSeconds(3);
        rig.Settle();
        Assert.Equal(2, fake.Log.Count(c => c == "New"));
        Assert.IsType<AudioOutputState.Running>(rig.Engine.Output);
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void An_exception_in_the_mix_never_reaches_Core_Audio_it_plays_silence_and_fails_the_engine()
    {
        using var rig = new CoreRig(new FakeCoreAudio());
        var voice = rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        rig.Pull(1024);
        rig.Engine.Mixer.DuringRender = () => throw new InvalidOperationException("boom");
        rig.Engine.Step();
        var got = rig.Fake.Pull(256);
        Assert.All(got, s => Assert.Equal(0f, s));
        rig.Settle();
        var failed = Assert.IsType<AudioOutputState.Failed>(rig.Engine.Output);
        Assert.Contains("boom", failed.Why);
        Assert.Contains("boom", Assert.IsType<VoiceState.Failed>(rig.Engine.State(voice)).Why);
        Assert.Contains("Dispose", rig.Fake.Log);
    }

    [Fact]
    public void A_unit_that_fails_to_dispose_keeps_the_handle_its_callback_finds_it_by()
    {
        var fake = new FakeCoreAudio { DisposeStatus = -1 };
        using var rig = new CoreRig(fake);
        rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        var old = fake.Callback;
        fake.Change(DefaultOutputDevice);
        rig.Settle();
        Assert.Contains("Dispose", fake.Log);
        // Not freed: the unit may still call back, and finds the old output behind its shut gate.
        var handle = GCHandle.FromIntPtr(old.RefCon);
        Assert.True(handle.IsAllocated);
        Assert.IsType<CoreAudioOutput>(handle.Target);
        var current = fake.Callback;
        SetCallback(fake, old);
        Assert.All(fake.Pull(256), s => Assert.Equal(0f, s));
        SetCallback(fake, current);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_open_that_fails_lets_go_of_what_it_made_within_the_wait_even_if_disposing_hangs(bool noDevice)
    {
        using var hold = new ManualResetEventSlim();
        var fake = new FakeCoreAudio { HoldDispose = hold };
        if (noDevice)
        {
            fake.Device = UnknownObject;
        }
        else
        {
            fake.InitializeStatus = -1;
        }

        using var rig = new CoreRig(fake, teardownWait: TimeSpan.FromMilliseconds(100));
        rig.Play(Constant(48_000, 0.5f));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        rig.Settle();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"Opening took {clock.Elapsed}.");
        Assert.IsType<AudioOutputState.NoDevice>(rig.Engine.Output);
        Assert.All(fake.TeardownThreads, name => Assert.Equal("zgf-audio-coreaudio-close", name));
        hold.Set();
    }

    [Fact]
    public void Properties_said_alongside_an_overload_that_werent_listened_for_change_nothing()
    {
        using var rig = new CoreRig(new FakeCoreAudio());
        rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        rig.Fake.Change(ProcessorOverload, 0x6a756e6b /* 'junk' */, 0x6d757465 /* 'mute' */);
        rig.Settle();
        Assert.Equal(1, rig.Engine.Counters.Discontinuities);
        Assert.Equal(1, rig.Fake.Log.Count(c => c == "New"));
    }

    [Fact]
    public void A_default_device_change_while_opening_is_seen_without_another_notification()
    {
        var fake = new FakeCoreAudio();
        fake.DuringInitialize = () =>
        {
            fake.DuringInitialize = null;
            fake.Change(DefaultOutputDevice);
        };
        using var rig = new CoreRig(fake);
        rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        rig.Settle();
        Assert.Equal(2, fake.Log.Count(c => c == "New"));
        Assert.IsType<AudioOutputState.Running>(rig.Engine.Output);
    }

    [Theory]
    [InlineData(BufferFrameSize)]
    [InlineData(Latency)]
    [InlineData(SafetyOffset)]
    public void A_change_in_what_makes_the_latency_is_read_again_and_said_without_reopening(uint selector)
    {
        var fake = new FakeCoreAudio();
        using var rig = new CoreRig(fake);
        var voice = rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        Assert.Equal(TimeSpan.Zero, Assert.IsType<AudioOutputState.Running>(rig.Engine.Output).Latency);
        fake.Latency = 960;
        fake.Change(selector);
        rig.SettleUntil(() => rig.Engine.Output is AudioOutputState.Running { Latency.TotalMilliseconds: 20 });
        Assert.Equal(1, fake.Log.Count(c => c == "New"));
        rig.Pull(4096);
        Assert.Equal(TimeSpan.FromSeconds((4096 - 256 - 960) / 48_000.0),
            Assert.IsType<VoiceState.Playing>(rig.Engine.State(voice)).Heard);
    }

    [Fact]
    public void A_latency_read_that_fails_keeps_the_last_good_one_and_is_tried_again_without_another_notification()
    {
        var fake = new FakeCoreAudio { Latency = 960 };
        var time = new ManualTime();
        using var rig = new CoreRig(fake, options: new AudioEngineOptions { Time = time });
        rig.Play(Constant(48_000, 0.5f));
        rig.SettleUntil(() => fake.LatencyReads >= 2);
        var reads = fake.LatencyReads;
        fake.Latency = 1920;
        fake.FailLatencyReads = 1;
        fake.Change(BufferFrameSize);
        rig.SettleUntil(() => fake.LatencyReads > reads);
        rig.Settle();
        Assert.Equal(TimeSpan.FromMilliseconds(20), Assert.IsType<AudioOutputState.Running>(rig.Engine.Output).Latency);
        // Not again while engine time stands still, however often the control thread steps.
        for (var i = 0; i < 5; i++)
        {
            Thread.Sleep(5);
            rig.Settle();
        }

        Assert.Equal(reads + 1, fake.LatencyReads);
        Assert.Equal(TimeSpan.FromMilliseconds(20), Assert.IsType<AudioOutputState.Running>(rig.Engine.Output).Latency);
        // Then, with time moving on, again without another notification.
        rig.SettleUntil(() =>
        {
            time.Now += TimeSpan.FromSeconds(2);
            return rig.Engine.Output is AudioOutputState.Running { Latency.TotalMilliseconds: 40 };
        });
    }

    [Fact]
    public void A_streams_latency_that_cant_be_read_keeps_the_whole_last_reading_rather_than_part_of_a_new_one()
    {
        // 960 frames of device latency and 480 of its stream's: 30 ms.
        var fake = new FakeCoreAudio { Latency = 960, HasStream = true, StreamLatency = 480 };
        var time = new ManualTime();
        using var rig = new CoreRig(fake, options: new AudioEngineOptions { Time = time });
        rig.Play(Constant(48_000, 0.5f));
        // The read after starting has got past its last part, so it can't be the one the failure below lands in.
        rig.SettleUntil(() => fake.StreamReads >= 2 && rig.Engine.Output is AudioOutputState.Running);
        Assert.Equal(TimeSpan.FromMilliseconds(30), Assert.IsType<AudioOutputState.Running>(rig.Engine.Output).Latency);
        var reads = fake.LatencyReads;
        fake.Latency = 1920;
        fake.FailStreamReads = 1;
        fake.Change(BufferFrameSize);
        rig.SettleUntil(() => fake.LatencyReads > reads);
        rig.Settle();
        // Not 40 ms (the device's new part alone): the last whole reading stands.
        Assert.Equal(TimeSpan.FromMilliseconds(30), Assert.IsType<AudioOutputState.Running>(rig.Engine.Output).Latency);
        rig.SettleUntil(() =>
        {
            time.Now += TimeSpan.FromSeconds(2);
            return rig.Engine.Output is AudioOutputState.Running { Latency.TotalMilliseconds: 50 };
        });
    }

    [Fact]
    public void A_latency_read_that_stalls_never_holds_up_reopening_or_shutting_down()
    {
        using var hold = new ManualResetEventSlim();
        var fake = new FakeCoreAudio();
        var rig = new CoreRig(fake);
        rig.Play(Constant(48_000, 0.5f));
        rig.SettleUntil(() => fake.LatencyReads >= 2);
        fake.HoldNextLatency = hold;
        fake.Change(BufferFrameSize);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        rig.SettleUntil(() => fake.HoldNextLatency == null);
        fake.Change(DefaultOutputDevice);
        rig.Settle();
        Assert.Equal(2, fake.Log.Count(c => c == "New"));
        Assert.IsType<AudioOutputState.Running>(rig.Engine.Output);
        rig.Dispose();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"It took {clock.Elapsed}.");
        hold.Set();
    }

    [Fact]
    public void Latency_is_counted_at_the_devices_rate_and_the_units_own_added()
    {
        // 384 kHz is past what we mix at, so the unit converts from 48 kHz: 3,840 device frames are 10 ms, and its
        // converter adds 1 ms.
        using var rig = new CoreRig(new FakeCoreAudio { Rate = 384_000, Latency = 3_840, UnitSeconds = 0.001 });
        rig.Play(Constant(48_000, 0.5f));
        rig.Settle();
        var running = Assert.IsType<AudioOutputState.Running>(rig.Engine.Output);
        Assert.Equal(48_000, running.Rate.Hertz);
        Assert.Equal(TimeSpan.FromMilliseconds(11), running.Latency);
    }

    [Theory]
    [InlineData(0x21646576, "'!dev'")]
    [InlineData(-50, "-50")]
    public void A_status_reads_as_its_four_characters_or_its_number(int status, string said)
    {
        Assert.Equal(said, CoreAudioOutput.Describe(status));
    }

    private static void SetCallback(FakeCoreAudio fake, (nint Proc, nint RefCon) callback)
    {
        unsafe
        {
            fake.SetRenderCallback(0, (delegate* unmanaged<nint, uint*, TimeStamp*, uint, uint, BufferList*, int>)callback.Proc,
                callback.RefCon);
        }
    }
}
