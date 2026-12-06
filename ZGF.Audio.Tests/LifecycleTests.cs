using System.Runtime.CompilerServices;
using ZGF.Audio.Signal;

namespace ZGF.Audio.Tests;

/// <summary>Voices through their lives: hand-overs, stops and ends heard late, seeks at awkward moments, and what the
/// engine holds and lets go of.</summary>
public class LifecycleTests
{
    private static AudioSource Constant(int rate, int frames, float value)
    {
        var samples = new float[frames * 2];
        Array.Fill(samples, value);
        return Wav.Open(Wav.Float32(rate, 2, samples));
    }

    private static AudioSource Ramp(int frames, int rate = 48_000) => Wav.Open(Wav.Float32(rate, 2, Wav.Ramp(frames)));

    [Fact]
    public void A_start_fades_in_along_the_raised_cosine()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        rig.Play(Constant(48_000, 4800, 0.5f));
        rig.Settle();
        var heard = rig.Pull(512);
        var shape = Signal.Ramp.Shape(240);
        for (var i = 0; i <= 240; i++)
        {
            Assert.Equal(0.5f * shape[i], heard[i * 2], 6);
        }

        Assert.Equal(0.5f, heard[300 * 2]);
    }

    [Fact]
    public void Commands_reach_the_mixer_only_in_update()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var voice = rig.Play(Constant(48_000, 48_000, 0.5f));
        rig.Settle();
        rig.Pull(1024);
        rig.Engine.Pause(voice);
        rig.Engine.Step();
        var before = rig.Output.Pull(512);
        Assert.Equal(0.5f, before[^2]);
        var after = rig.Pull(512);
        Assert.Equal(0f, after[^2]);
    }

    [Fact]
    public void A_stop_ends_only_once_its_fade_is_heard()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000, latency: 2048));
        var voice = rig.Play(Constant(48_000, 48_000, 0.5f));
        rig.Settle();
        rig.Pull(4096);
        rig.Engine.Stop(voice);
        rig.Pull(512);
        Assert.IsNotType<VoiceState.Ended>(rig.Engine.State(voice));
        rig.Pull(1024);
        Assert.IsNotType<VoiceState.Ended>(rig.Engine.State(voice));
        rig.Pull(1024);
        rig.Pull(256);
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
    }

    [Fact]
    public void A_sound_ends_only_once_its_last_frame_is_heard()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000, latency: 4096));
        var voice = rig.Play(Ramp(1000));
        rig.Settle();
        rig.Pull(4096);
        Assert.IsNotType<VoiceState.Ended>(rig.Engine.State(voice));
        rig.Pull(1024);
        rig.Pull(256);
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
    }

    [Fact]
    public void A_seek_with_less_left_than_its_fade_still_seeks()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var voice = rig.Play(Ramp(1000), new PlayOptions());
        rig.Settle();
        rig.Pull(900, chunk: 300);
        rig.Engine.Seek(voice, TimeSpan.Zero);
        // The old place's end (frame 1000) is heard within these; the voice plays on from the start regardless.
        var heard = rig.Pull(512);
        Assert.IsType<VoiceState.Playing>(rig.Engine.State(voice));
        Assert.Contains(heard, s => s != 0f);
        rig.Pull(4096);
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
    }

    [Fact]
    public void A_seek_then_a_pause_says_seeking_until_the_new_place_is_ready_then_paused_there()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var voice = rig.Play(Ramp(48_000));
        rig.Settle();
        rig.Pull(1024);
        rig.Engine.Seek(voice, TimeSpan.FromSeconds(0.5));
        rig.Engine.Pause(voice);
        rig.Pull(64);
        Assert.Equal(TimeSpan.FromSeconds(0.5), Assert.IsType<VoiceState.Seeking>(rig.Engine.State(voice)).To);
        rig.Pull(1024);
        Assert.Equal(TimeSpan.FromSeconds(0.5), Assert.IsType<VoiceState.Paused>(rig.Engine.State(voice)).At);
    }

    [Fact]
    public void An_empty_sound_ends_at_once_with_or_without_a_device()
    {
        var empty = Wav.Open(Wav.Float32(48_000, 2, []));
        using (var rig = new Rig(new ScriptedOutputs().ThenNoDevice()))
        {
            var voice = rig.Play(empty);
            rig.Settle();
            rig.Settle();
            Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
        }

        using (var rig = new Rig(new ScriptedOutputs().Then(48_000)))
        {
            var voice = rig.Play(empty);
            rig.Settle();
            rig.Pull(256);
            rig.Pull(256);
            Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
        }
    }

    [Fact]
    public void A_late_call_from_an_output_handed_over_never_reaches_the_mixer()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000).Then(48_000));
        rig.Play(Constant(48_000, 48_000, 0.5f));
        rig.Settle();
        rig.Pull(1024);
        var first = rig.Output;
        first.Lost = true;
        rig.Settle();
        Assert.NotSame(first, rig.Output);
        var rendered = false;
        rig.Engine.Mixer.DuringRender = () => rendered = true;
        var late = first.Pull(256);
        Assert.False(rendered);
        Assert.All(late, s => Assert.Equal(0f, s));
        rig.Output.Pull(256);
        Assert.True(rendered);
    }

    [Fact]
    public void A_rate_change_in_the_middle_of_a_gain_glide_carries_it_on()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000).Then(8_000));
        var voice = rig.Play(Constant(48_000, 96_000, 0.5f));
        rig.Settle();
        rig.Pull(1024);
        rig.Engine.SetGain(voice, Gain.Of(0.5f));
        rig.Pull(128);
        rig.Output.Lost = true;
        rig.Settle();
        var heard = rig.Pull(2048);
        Assert.Equal(0.25f, heard[^2], 3);
    }

    [Fact]
    public void Huge_samples_never_reach_the_output_as_anything_but_full_scale()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        rig.Play(Wav.Open(Wav.Float32(48_000, 1, Enumerable.Repeat(float.MaxValue, 4800).ToArray())),
            new PlayOptions { Gain = Gain.Of(4f), Pan = Pan.Of(1f) });
        rig.Settle();
        var heard = rig.Pull(2048);
        Assert.All(heard, s => Assert.True(float.IsFinite(s) && Math.Abs(s) <= 1f));
        Assert.Equal(1f, heard[1001]);
        Assert.Equal(0f, heard[1000]);
    }

    [Fact]
    public void A_freed_voice_lets_go_of_its_source()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var (weak, voice) = PlayShort(rig);
        rig.Settle();
        rig.Pull(2048);
        rig.Pull(256);
        rig.Settle();
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(weak.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference, Voice) PlayShort(Rig rig)
    {
        var source = Ramp(1000);
        return (new WeakReference(source), rig.Play(source));
    }

    [Fact]
    public void A_shared_table_is_counted_once_and_held_until_its_last_voice_goes()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var table = ResampleTable.WorstBytesFrom(44_100);
        var a = rig.Play(Ramp(48_000, 44_100));
        var one = rig.Engine.BytesHeld;
        var b = rig.Play(Ramp(48_000, 44_100));
        var own = rig.Engine.BytesHeld - one;
        Assert.Equal(one - table, own);
        rig.Settle();
        rig.Pull(1024);
        rig.Engine.Stop(a);
        rig.Pull(1024);
        rig.Settle();
        Assert.Equal(own + table, rig.Engine.BytesHeld);
        rig.Engine.Stop(b);
        rig.Pull(1024);
        rig.Settle();
        Assert.Equal(0, rig.Engine.BytesHeld);
    }

    [Fact]
    public void What_a_voice_holds_is_counted_once_at_its_most_and_no_change_of_output_moves_it()
    {
        // 48 kHz, then 8 kHz (the most a 44.1 kHz table can hold), then 44.1 kHz (none), then no device, with no
        // Update between the changes.
        using var rig = new Rig(new ScriptedOutputs().Then(48_000).Then(8_000).Then(44_100).ThenNoDevice());
        rig.Play(Ramp(96_000, 44_100));
        var counted = rig.Engine.BytesHeld;
        Assert.True(counted >= ResampleTable.WorstBytesFrom(44_100) + Resampler.WorstBytesFrom(44_100));
        Assert.Equal(ResampleTable.BytesFor(44_100, 8_000), ResampleTable.WorstBytesFrom(44_100));
        rig.Settle();
        rig.Pull(1024);
        for (var i = 0; i < 3; i++)
        {
            rig.Output.Lost = true;
            rig.Engine.Step();
        }

        rig.Engine.Update();
        Assert.IsType<AudioOutputState.NoDevice>(rig.Engine.Output);
        Assert.Equal(counted, rig.Engine.BytesHeld);
    }

    [Fact]
    public void At_most_eight_source_rates_play_so_no_output_rate_needs_more_than_eight_tables()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000).Then(96_000));
        int[] rates = [8_000, 11_025, 16_000, 22_050, 24_000, 32_000, 44_100, 88_200];
        foreach (var rate in rates)
        {
            rig.Play(Ramp(96_000, rate), new PlayOptions { Loop = true });
        }

        rig.Play(Ramp(96_000, 44_100), new PlayOptions { Loop = true });
        Assert.IsType<PlayResult.OverBudget>(rig.Engine.Play(Ramp(100, 48_000)));
        rig.Settle();
        rig.Pull(1024);
        Assert.Equal(8, rig.Engine.RatesCounted);
        rig.Output.Lost = true;
        rig.Settle();
        rig.Pull(1024);
        Assert.Equal(96_000, Assert.IsType<AudioOutputState.Running>(rig.Engine.Output).Rate.Hertz);
        Assert.Equal(8, rig.Engine.RatesCounted);
        Assert.InRange(rig.Engine.Worker.TablesHeld, 1, 8);
    }

    [Fact]
    public void Moving_to_a_new_rate_never_holds_more_than_eight_tables_at_once()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000).Then(96_000));
        int[] rates = [8_000, 11_025, 16_000, 22_050, 24_000, 32_000, 44_100, 88_200];
        foreach (var rate in rates.Concat(rates))
        {
            rig.Play(Ramp(96_000, rate), new PlayOptions { Loop = true });
        }

        rig.Settle();
        rig.Pull(1024);
        rig.Output.Lost = true;
        rig.Settle();
        rig.Pull(1024);
        Assert.Equal(8, rig.Engine.Worker.TablesHeld);
        Assert.Equal(8, rig.Engine.Worker.MostTablesHeld);
    }

    [Fact]
    public void A_pause_whose_fade_is_not_yet_heard_keeps_the_device()
    {
        var time = new ManualTime();
        using var rig = new Rig(new ScriptedOutputs().Then(48_000, latency: 2048).Then(48_000),
            new AudioEngineOptions { Time = time, IdleRelease = TimeSpan.Zero });
        var voice = rig.Play(Ramp(96_000));
        rig.Settle();
        rig.Pull(4096);
        rig.Engine.Pause(voice);
        rig.Pull(512);
        var first = rig.Output;
        rig.Settle();
        Assert.False(first.Closed);
        rig.Pull(2048);
        rig.Pull(256);
        rig.Settle();
        Assert.True(first.Closed);
        // Paused where the fade was heard to end: 4096 − 2048 heard when it paused, and the fade's 240 frames on from the
        // frame it began at (4096, mixed then).
        Assert.Equal(SampleRate.Of(48_000).Duration(4096 + 240), Assert.IsType<VoiceState.Paused>(rig.Engine.State(voice)).At);
    }

    [Fact]
    public void A_pause_at_the_end_ends_even_when_the_end_comes_after_the_device_is_let_go()
    {
        var time = new ManualTime();
        using var rig = new Rig(new ScriptedOutputs().Then(48_000),
            new AudioEngineOptions { Time = time, IdleRelease = TimeSpan.Zero });
        // Exactly a full ring of frames: the ring has no room for the end until the mixer reads a block.
        var voice = rig.Play(Ramp(24 * 1024));
        rig.Settle();
        var output = rig.Output;
        output.Pull(24 * 1024 - 240);
        rig.Engine.Pause(voice);
        rig.Engine.Update();
        output.Pull(240);
        output.Pull(256);
        rig.Engine.Control.Step();
        Assert.True(output.Closed);
        rig.Settle();
        rig.Settle();
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
    }

    [Theory]
    [InlineData(48_000)]
    [InlineData(44_100)]
    public void A_hand_over_after_a_sound_ended_plays_on_the_others(int nextRate)
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000).Then(nextRate));
        var shortOne = rig.Play(Ramp(1000));
        var longOne = rig.Play(Ramp(96_000));
        rig.Settle();
        rig.Pull(2048);
        rig.Pull(256);
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(shortOne));
        rig.Output.Lost = true;
        rig.Settle();
        rig.Pull(1024);
        Assert.IsType<VoiceState.Playing>(rig.Engine.State(longOne));
    }

    [Fact]
    public void A_sound_whose_end_comes_after_the_device_is_lost_ends_once_all_it_mixed_was_heard()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000).ThenNoDevice());
        // Exactly a full ring: the end can't be written until the mixer reads a block.
        var voice = rig.Play(Ramp(24 * 1024));
        rig.Settle();
        var output = rig.Output;
        output.Pull(24 * 1024);
        output.Pull(256);
        output.Lost = true;
        rig.Settle();
        rig.Settle();
        Assert.IsType<AudioOutputState.NoDevice>(rig.Engine.Output);
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
    }

    [Fact]
    public void A_pause_running_into_the_end_says_paused_until_it_ends()
    {
        // Codex's case: 10,000 frames, 2,048 frames of latency, paused 100 frames before the end.
        using var rig = new Rig(new ScriptedOutputs().Then(48_000, latency: 2048));
        var voice = rig.Play(Ramp(10_000));
        rig.Settle();
        rig.Pull(9_900, chunk: 9_900);
        rig.Engine.Pause(voice);
        rig.Pull(64, chunk: 64);
        Assert.IsType<VoiceState.Paused>(rig.Engine.State(voice));
        rig.Pull(64, chunk: 64);
        Assert.IsType<VoiceState.Paused>(rig.Engine.State(voice));
        rig.Engine.Pause(voice);
        rig.Pull(64, chunk: 64);
        Assert.IsType<VoiceState.Paused>(rig.Engine.State(voice));
        rig.Pull(2048);
        rig.Pull(256);
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
    }

    [Fact]
    public void A_pause_just_as_a_sound_runs_out_ends_it()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var voice = rig.Play(Ramp(1024));
        rig.Settle();
        rig.Pull(784, chunk: 784);
        rig.Engine.Pause(voice);
        rig.Pull(512);
        rig.Pull(256);
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
    }

    [Fact]
    public void A_hand_over_past_a_full_history_plays_on_from_the_oldest_place_held()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(8_000, latency: 6_000).Then(8_000));
        var voice = rig.Play(Wav.Open(Wav.Float32(8_000, 2, Wav.Ramp(80_000))));
        rig.Settle();
        rig.Pull(4000);
        // Pauses and resumes, each a gap in what is heard, until the history (2 s at 8 kHz in blocks, + 32: 47 runs)
        // drops its oldest; the output hears 6000 frames late, before all of them.
        for (var i = 0; i < 60; i++)
        {
            rig.Engine.Pause(voice);
            rig.Pull(64, chunk: 64);
            rig.Engine.Resume(voice);
            rig.Pull(64, chunk: 64);
        }

        rig.Output.Lost = true;
        rig.Settle();
        rig.Pull(2048);
        var playing = Assert.IsType<VoiceState.Playing>(rig.Engine.State(voice));
        Assert.True(playing.Heard > TimeSpan.FromSeconds(0.3), $"heard {playing.Heard}");
    }

    [Fact]
    public void A_paused_voice_lets_the_device_go_and_plays_on_when_resumed()
    {
        var time = new ManualTime();
        using var rig = new Rig(new ScriptedOutputs().Then(48_000).Then(48_000),
            new AudioEngineOptions { Time = time, IdleRelease = TimeSpan.FromSeconds(30) });
        var voice = rig.Play(Ramp(96_000));
        rig.Settle();
        rig.Pull(4800);
        rig.Engine.Pause(voice);
        rig.Pull(1024);
        var at = Assert.IsType<VoiceState.Paused>(rig.Engine.State(voice)).At;
        var first = rig.Output;
        time.Now += TimeSpan.FromSeconds(31);
        rig.Settle();
        Assert.True(first.Closed);
        Assert.IsType<AudioOutputState.Idle>(rig.Engine.Output);
        Assert.Equal(at, Assert.IsType<VoiceState.Paused>(rig.Engine.State(voice)).At);
        rig.Engine.Resume(voice);
        rig.Settle();
        Assert.NotSame(first, rig.Output);
        var heard = rig.Pull(1024);
        rig.Pull(256);
        // It goes on from where it paused, after a gap while its new place decodes (the ring held blocks from before
        // the pause, dropped as the new output first renders): 300 frames into it, past the fade in, it is at the
        // paused place + 300. The fade in's first frame is silent.
        var start = Array.FindIndex(heard, s => s != 0f) / 2 - 1;
        var frame = SampleRate.Of(48_000).FrameAt(at) + 300;
        Assert.Equal((frame % 30_000) / 32768f, heard[(start + 300) * 2], 4);
        Assert.IsType<VoiceState.Playing>(rig.Engine.State(voice));
    }

    [Fact]
    public void A_paused_empty_sound_ends_on_a_running_output()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        rig.Play(Ramp(48_000), new PlayOptions { Loop = true });
        rig.Settle();
        rig.Pull(512);
        var empty = rig.Play(Wav.Open(Wav.Float32(48_000, 2, [])));
        rig.Engine.Pause(empty);
        rig.Pull(256);
        rig.Pull(256);
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(empty));
    }

    [Fact]
    public void A_failed_engine_answers_every_play_with_a_failed_voice_and_holds_no_slot_for_it()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000), new AudioEngineOptions { Voices = 1 });
        rig.Play(Ramp(48_000));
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
        for (var i = 0; i < 20; i++)
        {
            var voice = Assert.IsType<PlayResult.Started>(rig.Engine.Play(Ramp(100))).Voice;
            rig.Engine.Update();
            Assert.IsType<VoiceState.Failed>(rig.Engine.State(voice));
        }

        release.Set();
        render.Join();
    }

    [Fact]
    public void A_disposed_engine_lets_go_of_what_it_was_playing()
    {
        var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var (weak, _) = PlayShort(rig);
        rig.Settle();
        rig.Pull(256);
        rig.Dispose();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(weak.IsAlive);
        GC.KeepAlive(rig);
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void Rendering_allocates_nothing_through_starts_seeks_stops_and_ends()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(44_100));
        AudioSource[] sources =
        [
            Wav.Open(Wav.Float32(48_000, 2, Wav.Sine(48_000, 2, 2400, 440))),
            Wav.Open(Wav.Pcm16(44_100, 1, Wav.Sine(44_100, 1, 3000, 660))),
            Wav.Open(Wav.Float32(22_050, 2, Wav.Sine(22_050, 2, 1000, 220))),
        ];
        var voices = new List<Voice> { rig.Play(sources[0], new PlayOptions { Loop = true }) };
        rig.Settle();
        var buffer = new float[128 * 2];
        long allocated = 0;
        for (var i = 1; i < 10_000; i++)
        {
            if (i % 40 == 0 && rig.Engine.Play(sources[i / 40 % 3], new PlayOptions { Loop = i % 120 == 0 }) is PlayResult.Started started)
            {
                voices.Add(started.Voice);
            }

            if (i % 37 == 0 && voices.Count > 0)
            {
                rig.Engine.Seek(voices[i % voices.Count], TimeSpan.FromMilliseconds(i % 30));
            }

            if (i % 53 == 0 && voices.Count > 0)
            {
                rig.Engine.Stop(voices[i * 7 % voices.Count]);
            }

            if (i % 61 == 0 && voices.Count > 0)
            {
                rig.Engine.Pause(voices[i % voices.Count]);
            }

            if (i % 67 == 0 && voices.Count > 0)
            {
                rig.Engine.Resume(voices[i % voices.Count]);
            }

            rig.Engine.Update();
            voices.RemoveAll(v => rig.Engine.State(v) is VoiceState.Ended or VoiceState.Failed or VoiceState.Gone);
            rig.Engine.Step();
            var before = GC.GetAllocatedBytesForCurrentThread();
            rig.Output.PullInto(buffer);
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
    }
}
