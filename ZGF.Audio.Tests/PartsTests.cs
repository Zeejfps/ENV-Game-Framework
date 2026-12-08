using ZGF.Audio.Engine;
using ZGF.Audio.Signal;

namespace ZGF.Audio.Tests;

public class UnitsTests
{
    [Fact]
    public void Gain_and_pan_clamp_and_refuse_non_finite()
    {
        Assert.Equal(4f, Gain.Of(10f).Value);
        Assert.Equal(0f, Gain.Of(-1f).Value);
        Assert.Equal(-1f, Pan.Of(-3f).Value);
        Assert.Throws<ArgumentOutOfRangeException>(() => Gain.Of(float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => Pan.Of(float.PositiveInfinity));
    }

    [Fact]
    public void Sample_rates_are_eight_to_one_ninety_two_kilohertz()
    {
        Assert.False(SampleRate.TryOf(7_999, out _));
        Assert.False(SampleRate.TryOf(192_001, out _));
        Assert.Equal(TimeSpan.FromSeconds(1), SampleRate.Of(48_000).Duration(48_000));
        Assert.Equal(24_000, SampleRate.Of(48_000).FrameAt(TimeSpan.FromSeconds(0.5)));
        Assert.Equal(0, SampleRate.Of(48_000).FrameAt(TimeSpan.FromSeconds(-1)));
    }
}

public class TripleBufferTests
{
    private struct Pair
    {
        public long A;
        public long B;
    }

    [Fact]
    public void The_newest_value_wins()
    {
        var buffer = new TripleBuffer<int>();
        Assert.False(buffer.TryTake());
        buffer.Back = 1;
        buffer.Publish();
        buffer.Back = 2;
        buffer.Publish();
        Assert.True(buffer.TryTake());
        Assert.Equal(2, buffer.Front);
        Assert.False(buffer.TryTake());
        Assert.Equal(2, buffer.Front);
    }

    [Fact]
    public void A_reader_never_sees_a_torn_value()
    {
        var buffer = new TripleBuffer<Pair>();
        const long count = 2_000_000;
        var writer = new Thread(() =>
        {
            for (long i = 1; i <= count; i++)
            {
                buffer.Back.A = i;
                buffer.Back.B = -i;
                buffer.Publish();
            }
        });
        writer.Start();
        long last = 0;
        while (last < count)
        {
            if (buffer.TryTake())
            {
                var front = buffer.Front;
                Assert.Equal(front.A, -front.B);
                Assert.True(front.A > last);
                last = front.A;
            }
        }

        writer.Join();
    }
}

public class DecodeWorkerTests
{
    [Fact]
    public void Asks_from_before_a_rate_change_build_nothing()
    {
        int[] rates = [8_000, 11_025, 16_000, 22_050, 24_000, 32_000, 44_100, 88_200];
        var channels = Enumerable.Range(0, 16).Select(_ => new VoiceChannel()).ToArray();
        long dirty = 0;
        var worker = new DecodeWorker(channels, () => Interlocked.Exchange(ref dirty, 0));
        void Ask(int slot, int epoch, int generation, int rate)
        {
            ref var ask = ref channels[slot].Asks.Back;
            ask = new Ask { Play = 1, Epoch = epoch, Generation = generation, Rate = rate, From = 0 };
            channels[slot].Asks.Publish();
            dirty |= 1L << slot;
        }

        for (var slot = 0; slot < 16; slot++)
        {
            var source = Wav.Open(Wav.Float32(rates[slot % 8], 2, Wav.Ramp(48_000)));
            channels[slot].Setup = new VoiceSetup(1, source, new Ring(4), StartAt: 0, SeekBase: 0) { Loop = true };
            Ask(slot, 1, 1, 48_000);
        }

        worker.Step();
        Assert.Equal(8, worker.TablesHeld);

        // Slot 0 moves to 96 kHz first; the others' seeks, asked before the change, are taken after it.
        Ask(0, 2, 2, 96_000);
        worker.Step();
        for (var slot = 1; slot < 16; slot++)
        {
            Ask(slot, 2, 1, 48_000);
        }

        worker.Step();
        Assert.Equal(1, worker.TablesHeld);
        for (var slot = 1; slot < 16; slot++)
        {
            Ask(slot, 3, 2, 96_000);
        }

        worker.Step();
        Assert.Equal(8, worker.TablesHeld);
        Assert.Equal(8, worker.MostTablesHeld);
    }
}

public class TimelineTests
{
    [Fact]
    public void Contiguous_runs_merge_and_gaps_hold_where_they_stopped()
    {
        var timeline = new Timeline(4);
        timeline.Add(100, 10, 0, 1, 1);
        timeline.Add(110, 10, 10, 1, 1);
        Assert.Equal(1, timeline.Runs);
        Assert.Equal(15, timeline.PositionAt(115, out _));
        // Paused from 120 to 200, then on from 20.
        timeline.Add(200, 10, 20, 1, 1);
        Assert.Equal(2, timeline.Runs);
        Assert.Equal(20, timeline.PositionAt(150, out _));
        Assert.Equal(25, timeline.PositionAt(205, out _));
        Assert.Equal(-1, timeline.PositionAt(50, out _));
    }

    [Fact]
    public void The_oldest_run_is_dropped_for_room_and_older_times_read_the_oldest_held()
    {
        var timeline = new Timeline(2);
        Assert.False(timeline.Add(0, 1, 0, 1, 1));
        Assert.False(timeline.Add(5, 1, 50, 1, 1));
        Assert.True(timeline.Add(10, 1, 100, 1, 1));
        Assert.Equal(50, timeline.PositionAt(2, out _));
        timeline.Clear();
        timeline.Add(10, 1, 100, 1, 1);
        Assert.Equal(-1, timeline.PositionAt(2, out _));
    }
}

public class ResamplerTests
{
    private static float[] Run(int from, int to, float[] stereo, int feedChunk, int produceChunk, long startTicks = 0)
    {
        var resampler = new Resampler(from, to, from == to ? null : ResampleTable.Build(from, to));
        resampler.Restart(startTicks);
        var frames = stereo.Length / 2;
        var end = frames * resampler.Den;
        var output = new List<float>();
        var buffer = new float[produceChunk * 2];
        var zeros = new float[feedChunk * 2];
        while (true)
        {
            var made = resampler.Produce(buffer, end);
            output.AddRange(buffer.AsSpan(0, made * 2).ToArray());
            if (resampler.Time >= end)
            {
                return output.ToArray();
            }

            if (made > 0)
            {
                continue;
            }

            resampler.Compact();
            var next = resampler.NextFeed;
            var n = Math.Min(feedChunk, resampler.Room);
            if (next < 0)
            {
                n = (int)Math.Min(n, -next);
                resampler.Feed(zeros, n);
            }
            else if (next >= frames)
            {
                resampler.Feed(zeros, n);
            }
            else
            {
                n = (int)Math.Min(n, frames - next);
                resampler.Feed(stereo.AsSpan((int)next * 2), n);
            }
        }
    }

    [Fact]
    public void The_same_rate_copies_exactly()
    {
        var input = Wav.Ramp(5000);
        Assert.Equal(input, Run(48_000, 48_000, input, 333, 100));
    }

    [Theory]
    [InlineData(44_100, 48_000)]
    [InlineData(48_000, 44_100)]
    [InlineData(22_050, 48_000)]
    [InlineData(192_000, 8_000)]
    public void Output_does_not_depend_on_how_it_is_fed_or_drawn(int from, int to)
    {
        var input = Wav.Sine(from, 2, 20_000, 440);
        var a = Run(from, to, input, 4096, 1024);
        var b = Run(from, to, input, 37, 13);
        Assert.Equal(a, b);
        Assert.Equal((long)Math.Ceiling(20_000.0 * to / from), a.Length / 2);
    }

    [Theory]
    [InlineData(44_100, 48_000, 1000)]
    [InlineData(48_000, 44_100, 15_000)]
    [InlineData(22_050, 48_000, 8000)]
    public void A_tone_in_the_passband_keeps_its_level(int from, int to, double hertz)
    {
        var output = Run(from, to, Wav.Sine(from, 2, from, hertz), 1024, 1024);
        var level = Level(output, to, hertz, to / 4, to / 2);
        Assert.InRange(20 * Math.Log10(level / 0.5), -0.1, 0.1);
    }

    [Fact]
    public void Images_are_far_below_the_tone_when_upsampling()
    {
        // 44.1 → 48 kHz: a 15 kHz tone's image at 44.1 − 15 = 29.1 kHz is above 24 kHz and folds back to 18.9 kHz.
        var output = Run(44_100, 48_000, Wav.Sine(44_100, 2, 44_100, 15_000), 1024, 1024);
        var tone = Level(output, 48_000, 15_000, 12_000, 24_000);
        var image = Level(output, 48_000, 18_900, 12_000, 24_000);
        Assert.True(20 * Math.Log10(image / tone) < -80, $"image at {20 * Math.Log10(image / tone):0.0} dB");
    }

    [Fact]
    public void Aliases_are_far_below_when_downsampling()
    {
        // 48 → 44.1 kHz: a 23 kHz tone is above the new Nyquist and would alias to 21.1 kHz.
        var input = Wav.Sine(48_000, 2, 48_000, 23_000);
        var output = Run(48_000, 44_100, input, 1024, 1024);
        var reference = Level(Run(48_000, 44_100, Wav.Sine(48_000, 2, 48_000, 1000), 1024, 1024), 44_100, 1000, 11_025, 22_050);
        var alias = Level(output, 44_100, 21_100, 11_025, 22_050);
        Assert.True(20 * Math.Log10(alias / reference) < -80, $"alias at {20 * Math.Log10(alias / reference):0.0} dB");
    }

    /// <summary>The amplitude at <paramref name="hertz"/> of the left channel over frames from to to, by a Hann-windowed
    /// single-bin DFT.</summary>
    private static double Level(float[] stereo, int rate, double hertz, int from, int to)
    {
        double re = 0, im = 0, window = 0;
        var n = to - from;
        for (var i = 0; i < n; i++)
        {
            var w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n);
            var x = stereo[(from + i) * 2] * w;
            var angle = 2 * Math.PI * hertz * (from + i) / rate;
            re += x * Math.Cos(angle);
            im -= x * Math.Sin(angle);
            window += w;
        }

        return 2 * Math.Sqrt(re * re + im * im) / window;
    }
}
