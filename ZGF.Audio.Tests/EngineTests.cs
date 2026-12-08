using ZGF.Audio.Output;

namespace ZGF.Audio.Tests;

public class EngineTests
{
    private static AudioSource Ramp(int frames, int rate = 48_000) => Wav.Open(Wav.Float32(rate, 2, Wav.Ramp(frames)));

    [Fact]
    public void A_sound_at_the_output_rate_plays_bit_for_bit_and_ends()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var samples = Wav.Ramp(10_000);
        var voice = rig.Play(Wav.Open(Wav.Float32(48_000, 2, samples)));
        rig.Settle();
        Assert.IsType<AudioOutputState.Running>(rig.Engine.Output);
        var heard = rig.Pull(12_000);
        // Past the start's 5 ms (240 frames) it is the file, sample for sample.
        Assert.Equal(samples[480..], heard[480..20_000]);
        Assert.All(heard[20_000..], s => Assert.Equal(0f, s));
        rig.Pull(256);
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
    }

    [Fact]
    public void Playing_reports_where_it_is_heard()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var voice = rig.Play(Ramp(48_000));
        rig.Settle();
        Assert.IsType<VoiceState.Starting>(rig.Engine.State(voice));
        rig.Pull(4800);
        rig.Pull(256);
        var playing = Assert.IsType<VoiceState.Playing>(rig.Engine.State(voice));
        // Everything rendered before the last pull is heard: 4800 frames, 0.1 s.
        Assert.Equal(TimeSpan.FromSeconds(0.1), playing.Heard);
    }

    [Fact]
    public void Ended_frees_the_slot_and_the_budget_and_a_reused_slot_reads_gone()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000), new AudioEngineOptions { Voices = 1 });
        var first = rig.Play(Ramp(1000));
        Assert.IsType<PlayResult.NoVoiceFree>(rig.Engine.Play(Ramp(1000)));
        rig.Settle();
        rig.Pull(2048);
        rig.Pull(256);
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(first));
        Assert.Equal(0, rig.Engine.BytesHeld);
        var second = rig.Play(Ramp(1000));
        Assert.Equal(first.Slot, second.Slot);
        Assert.IsType<VoiceState.Gone>(rig.Engine.State(first));
        Assert.IsType<VoiceState.Starting>(rig.Engine.State(second));
    }

    [Fact]
    public void A_handle_from_another_engine_is_gone()
    {
        using var a = new Rig(new ScriptedOutputs().Then(48_000));
        using var b = new Rig(new ScriptedOutputs().Then(48_000));
        var voice = a.Play(Ramp(1000));
        Assert.IsType<VoiceState.Gone>(b.Engine.State(voice));
        b.Engine.Stop(voice);
        Assert.IsType<VoiceState.Starting>(a.Engine.State(voice));
    }

    [Fact]
    public void Over_budget_says_what_was_needed()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000), new AudioEngineOptions { BudgetBytes = 50_000 });
        var result = Assert.IsType<PlayResult.OverBudget>(rig.Engine.Play(Ramp(1000)));
        Assert.True(result.Needed > result.Left);
    }

    [Fact]
    public void Stop_fades_out_and_ends()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var voice = rig.Play(Wav.Open(Wav.Float32(48_000, 2, Constant(48_000, 0.5f))));
        rig.Settle();
        rig.Pull(1024);
        rig.Engine.Stop(voice);
        var fade = rig.Pull(1024);
        // 5 ms at 48 kHz is 240 frames: falling, then silent.
        Assert.True(fade[0] > 0.49f);
        Assert.True(fade[120 * 2] is > 0.1f and < 0.4f);
        Assert.All(fade[(241 * 2)..], s => Assert.Equal(0f, s));
        rig.Pull(256);
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
    }

    [Fact]
    public void Pause_holds_and_resume_goes_on_where_it_left_off()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var voice = rig.Play(Ramp(48_000));
        rig.Settle();
        rig.Pull(4800);
        rig.Engine.Pause(voice);
        var paused = rig.Pull(2048);
        Assert.All(paused[(241 * 2)..], s => Assert.Equal(0f, s));
        var at = Assert.IsType<VoiceState.Paused>(rig.Engine.State(voice)).At;
        Assert.Equal(TimeSpan.FromSeconds((4800 + 240) / 48_000.0), at);
        rig.Engine.Resume(voice);
        var resumed = rig.Pull(1024);
        // After the fade in, the ramp goes on from the frame it paused at.
        var frame = 4800 + 240 + 300;
        Assert.Equal(frame / 32768f, resumed[300 * 2], 5);
    }

    [Fact]
    public void Seek_while_playing_fades_moves_and_fades_in()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var voice = rig.Play(Ramp(48_000));
        rig.Settle();
        rig.Pull(1024);
        rig.Engine.Seek(voice, TimeSpan.FromSeconds(0.5));
        rig.Pull(240);
        rig.Engine.Update();
        Assert.Equal(TimeSpan.FromSeconds(0.5), Assert.IsType<VoiceState.Seeking>(rig.Engine.State(voice)).To);
        var after = rig.Pull(2048);
        // The fade in's first frame is silent.
        var first = Array.FindIndex(after, s => s != 0f) / 2 - 1;
        var playing = Assert.IsType<VoiceState.Playing>(rig.Engine.State(voice));
        Assert.True(playing.Heard >= TimeSpan.FromSeconds(0.5));
        // Past its fade in, frame k of the new place is 24000 + k.
        var k = first + 300;
        Assert.Equal(((24_000 + 300) % 30_000) / 32768f, after[k * 2], 5);
    }

    [Fact]
    public void Seek_while_paused_stays_paused_there()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var voice = rig.Play(Ramp(48_000));
        rig.Settle();
        rig.Pull(1024);
        rig.Engine.Pause(voice);
        rig.Pull(512);
        rig.Engine.Seek(voice, TimeSpan.FromSeconds(0.25));
        rig.Pull(512);
        Assert.Equal(TimeSpan.FromSeconds(0.25), Assert.IsType<VoiceState.Paused>(rig.Engine.State(voice)).At);
    }

    [Fact]
    public void A_loop_runs_across_its_seam_without_a_gap()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var samples = Wav.Ramp(1000);
        var voice = rig.Play(Wav.Open(Wav.Float32(48_000, 2, samples)), new PlayOptions { Loop = true });
        rig.Settle();
        var heard = rig.Pull(3500);
        for (var i = 240; i < 3500; i++)
        {
            Assert.Equal(samples[(i % 1000) * 2], heard[i * 2]);
        }

        // The last render (of 256-frame pulls) started at 3328, which is heard: 328 into the loop.
        var playing = Assert.IsType<VoiceState.Playing>(rig.Engine.State(voice));
        Assert.Equal(SampleRate.Of(48_000).Duration(328), playing.Heard);
    }

    [Fact]
    public void A_loop_asked_while_playing_runs_on_past_the_end_without_a_break()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var samples = Wav.Ramp(48_000);
        var voice = rig.Play(Wav.Open(Wav.Float32(48_000, 2, samples)));
        rig.Settle();
        rig.Pull(4800);
        rig.Engine.SetLoop(voice, true);
        var heard = rig.Pull(60_000);
        for (var i = 0; i < 60_000; i++)
        {
            Assert.Equal(samples[((4800 + i) % 48_000) * 2], heard[i * 2]);
        }

        Assert.IsType<VoiceState.Playing>(rig.Engine.State(voice));
    }

    [Fact]
    public void A_loop_turned_off_plays_out_its_pass_and_ends()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var samples = Wav.Ramp(48_000);
        var voice = rig.Play(Wav.Open(Wav.Float32(48_000, 2, samples)), new PlayOptions { Loop = true });
        rig.Settle();
        rig.Pull(50_000);
        rig.Engine.SetLoop(voice, false);
        var heard = rig.Pull(50_000);
        // Two passes end at 96000: 46000 frames on from 50000.
        for (var i = 0; i < 46_000; i++)
        {
            Assert.Equal(samples[((50_000 + i) % 48_000) * 2], heard[i * 2]);
        }

        Assert.All(heard[(46_000 * 2)..], s => Assert.Equal(0f, s));
        rig.Pull(256);
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
    }

    [Fact]
    public void A_loop_asked_once_the_end_is_made_starts_it_again()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var samples = Wav.Ramp(4800);
        var voice = rig.Play(Wav.Open(Wav.Float32(48_000, 2, samples)));
        rig.Settle();
        // The worker has made the whole sound and its end.
        rig.Pull(1024);
        rig.Engine.SetLoop(voice, true);
        var heard = rig.Pull(9600);
        Assert.IsType<VoiceState.Playing>(rig.Engine.State(voice));
        Assert.Contains(heard[(4000 * 2)..], s => s != 0f);
    }

    [Fact]
    public void Gain_and_pan_scale_the_sides()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        rig.Play(Wav.Open(Wav.Float32(48_000, 2, Constant(4800, 0.5f))), new PlayOptions { Gain = Gain.Of(0.5f), Pan = Pan.Of(0.5f) });
        rig.Settle();
        var heard = rig.Pull(1024);
        Assert.Equal(0.125f, heard[600], 5);
        Assert.Equal(0.25f, heard[601], 5);
    }

    [Fact]
    public void A_sound_at_another_rate_is_resampled_to_the_output()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var voice = rig.Play(Wav.Open(Wav.Float32(44_100, 2, Wav.Sine(44_100, 2, 44_100, 1000))));
        rig.Settle();
        var heard = rig.Pull(48_000);
        var peak = heard[4800..43_200].Max();
        Assert.InRange(peak, 0.49f, 0.51f);
        rig.Pull(1024);
        rig.Pull(256);
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
    }

    [Fact]
    public void Without_a_device_voices_hold_and_stop_still_ends_them()
    {
        using var rig = new Rig(new ScriptedOutputs().ThenNoDevice());
        var voice = rig.Play(Ramp(1000));
        rig.Settle();
        Assert.IsType<AudioOutputState.NoDevice>(rig.Engine.Output);
        Assert.IsType<VoiceState.Starting>(rig.Engine.State(voice));
        rig.Engine.Stop(voice);
        rig.Settle();
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
        Assert.Equal(0, rig.Engine.BytesHeld);
    }

    [Fact]
    public void A_lost_device_hands_over_and_plays_on_from_what_was_heard()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000).Then(44_100));
        var voice = rig.Play(Ramp(48_000));
        rig.Settle();
        var first = rig.Output;
        rig.Pull(4800);
        // The device goes with 2048 frames rendered and unheard.
        first.Pull(2048);
        first.Lost = true;
        rig.Settle();
        Assert.True(first.Closed);
        var second = rig.Output;
        Assert.NotSame(first, second);
        Assert.IsType<AudioOutputState.Running>(rig.Engine.Output);
        rig.Pull(4410);
        rig.Pull(256);
        var playing = Assert.IsType<VoiceState.Playing>(rig.Engine.State(voice));
        // It goes on from 0.1 s (heard), not 0.1 s + 2048 frames (rendered).
        Assert.InRange(playing.Heard.TotalSeconds, 0.199, 0.201);
    }

    [Fact]
    public void The_device_is_let_go_after_a_quiet_spell()
    {
        var time = new ManualTime();
        using var rig = new Rig(new ScriptedOutputs().Then(48_000), new AudioEngineOptions { Time = time, IdleRelease = TimeSpan.FromSeconds(30) });
        rig.Play(Ramp(1000));
        rig.Settle();
        rig.Pull(2048);
        rig.Pull(256);
        time.Now += TimeSpan.FromSeconds(31);
        rig.Settle();
        Assert.True(rig.Output.Closed);
        Assert.IsType<AudioOutputState.Idle>(rig.Engine.Output);
    }

    [Fact]
    public void Rendering_does_not_allocate()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(44_100));
        for (var i = 0; i < 8; i++)
        {
            rig.Play(Wav.Open(Wav.Float32(48_000, 2, Wav.Sine(48_000, 2, 48_000, 300 + i))), new PlayOptions { Loop = true });
        }

        rig.Settle();
        var buffer = new float[512 * 2];
        for (var i = 0; i < 20; i++)
        {
            rig.Engine.Step();
            rig.Output.PullInto(buffer);
        }

        rig.Engine.Step();
        var before = GC.GetAllocatedBytesForCurrentThread();
        rig.Output.PullInto(buffer);
        rig.Output.PullInto(buffer);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void A_render_stuck_in_the_gate_fails_the_engine_and_every_voice()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var voice = rig.Play(Ramp(48_000));
        rig.Settle();
        var inside = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        rig.Engine.Mixer.DuringRender = () =>
        {
            inside.Set();
            release.Wait();
        };
        var output = rig.Output;
        var render = new Thread(() => output.Pull(256));
        render.Start();
        inside.Wait();
        output.Lost = true;
        rig.Engine.Control.Step();
        rig.Engine.Update();
        Assert.IsType<AudioOutputState.Failed>(rig.Engine.Output);
        Assert.False(output.Closed);
        Assert.IsType<VoiceState.Failed>(rig.Engine.State(voice));
        var later = Assert.IsType<PlayResult.Started>(rig.Engine.Play(Ramp(1000))).Voice;
        Assert.IsType<VoiceState.Failed>(rig.Engine.State(later));
        release.Set();
        render.Join();
    }

    private static float[] Constant(int frames, float value)
    {
        var samples = new float[frames * 2];
        Array.Fill(samples, value);
        return samples;
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void CanPlay_IsFalseOnlyWhereThePlatformHasNoOutput_AndTheEngineWaitsForOne()
    {
        using var none = AudioEngine.Stepped(new AudioEngineOptions(), new NoOutputs("No audio output on this platform yet."));
        using var runsOn = AudioEngine.Stepped(new AudioEngineOptions { WhenSilent = WhenSilent.RunOn }, new NoOutputs("none"));
        using var toNone = AudioEngine.Stepped(new AudioEngineOptions(), new NullOutputs());
        using var device = AudioEngine.Stepped(new AudioEngineOptions(), new ScriptedOutputs());

        Assert.False(none.CanPlay);
        Assert.True(runsOn.CanPlay);
        Assert.True(toNone.CanPlay);
        Assert.True(device.CanPlay);
    }
}

public class ThreadedEngineTests
{
    [Fact]
    public void On_its_own_threads_a_sound_plays_to_its_end_on_the_null_output()
    {
        using var engine = AudioEngine.Start(new AudioEngineOptions { Output = OutputChoice.None });
        var source = Wav.Open(Wav.Pcm16(22_050, 1, Wav.Sine(22_050, 1, 4410, 440)));
        var voice = Assert.IsType<PlayResult.Started>(engine.Play(source)).Voice;
        var sawPlaying = false;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (engine.State(voice) is not VoiceState.Ended && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(10);
            engine.Update();
            sawPlaying |= engine.State(voice) is VoiceState.Playing;
        }

        Assert.IsType<AudioOutputState.Running>(engine.Output);
        Assert.True(sawPlaying);
        Assert.IsType<VoiceState.Ended>(engine.State(voice));
        Assert.Equal(0, engine.Counters.Starved);
    }

    [Fact]
    public void On_the_system_output_a_silent_sound_plays_to_its_end_or_without_a_device_waits()
    {
        using var engine = AudioEngine.Start(new AudioEngineOptions());
        var voice = Assert.IsType<PlayResult.Started>(engine.Play(Wav.Open(Wav.Pcm16(8000, 1, new float[800])))).Voice;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (engine.Output is not AudioOutputState.NoDevice && engine.State(voice) is not VoiceState.Ended
               && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(10);
            engine.Update();
        }

        if (engine.Output is AudioOutputState.NoDevice)
        {
            // No output on this platform yet, or none plugged in (CI).
            Assert.IsType<VoiceState.Starting>(engine.State(voice));
        }
        else
        {
            Assert.True(OperatingSystem.IsMacOS() || OperatingSystem.IsWindows());
            Assert.IsType<VoiceState.Ended>(engine.State(voice));
        }
    }
}
