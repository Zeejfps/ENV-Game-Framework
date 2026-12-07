using ZGF.Audio.Decoding;
using ZGF.Audio.Signal;

namespace ZGF.Audio.Tests;

/// <summary>Ogg Vorbis voices in the engine (milestone 7), stepped over scripted outputs: heard as decoded, looped
/// without a seam, damaged audio heard finite, and a voice whose decoder fails leaving the others as they were.</summary>
public class VorbisEngineTests
{
    private static AudioSource Source(string name) =>
        Assert.IsType<AudioOpen.Opened>(AudioOpener.Open(File.ReadAllBytes(OggBuild.FixturePath(name + ".ogg")),
            AudioOpenLimits.Default, CancellationToken.None)).Source;

    private static float[] Decoded(string name) =>
        VorbisDecoderTests.ReadAll(VorbisDecoderTests.OpenFixture(name).Decoder, clamped: true);

    [Fact]
    public void A_vorbis_voice_at_the_output_rate_is_heard_as_decoded_and_ends()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(44_100));
        var decoded = Decoded("sine-stereo-44k");
        var voice = rig.Play(Source("sine-stereo-44k"));
        rig.Settle();
        var frames = decoded.Length / 2;
        var heard = rig.Pull(frames + 1000);

        // Past the start's 5 ms fade it is the decode, sample for sample, then silence.
        Assert.Equal(decoded[480..], heard[480..decoded.Length]);
        Assert.All(heard[decoded.Length..], s => Assert.Equal(0f, s));
        rig.Pull(256);
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
    }

    [Fact]
    public void A_looped_vorbis_voice_runs_across_its_seam_without_a_gap()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(44_100));
        var decoded = Decoded("odd-length-stereo-44k");
        var frames = decoded.Length / 2;
        rig.Play(Source("odd-length-stereo-44k"), new PlayOptions { Loop = true });
        rig.Settle();
        var heard = rig.Pull(frames * 3 + 100);
        for (var i = 240; i < frames * 3 + 100; i++)
        {
            Assert.True(heard[i * 2] == decoded[i % frames * 2] && heard[i * 2 + 1] == decoded[i % frames * 2 + 1],
                $"frame {i}: {heard[i * 2]} not {decoded[i % frames * 2]}");
        }
    }

    [Fact]
    public void A_looped_vorbis_voice_resampled_sounds_as_its_loops_laid_end_to_end()
    {
        // At 48 kHz the loop goes through the resampler: what is heard must be what three copies of the decode one after
        // another (a WAV of them, played once) are heard as, through the same resampler.
        var decoded = Decoded("odd-length-stereo-44k");
        var frames = decoded.Length / 2;
        var outputFrames = (int)((long)frames * 3 * 48_000 / 44_100) - 2000;

        using var looped = new Rig(new ScriptedOutputs().Then(48_000));
        looped.Play(Source("odd-length-stereo-44k"), new PlayOptions { Loop = true });
        looped.Settle();
        var heard = looped.Pull(outputFrames);

        using var laid = new Rig(new ScriptedOutputs().Then(48_000));
        laid.Play(Wav.Open(Wav.Float32(44_100, 2, [.. decoded, .. decoded, .. decoded])));
        laid.Settle();
        var expected = laid.Pull(outputFrames);

        Assert.Equal(expected, heard);
    }

    [Fact]
    public void Damaged_vorbis_audio_is_heard_finite_and_plays_to_its_end()
    {
        // Audio packets' bytes flipped past their first (whose mode sets the block sizes, so the timeline, and is a
        // different damage) and the pages' CRCs made good again, so the damage reaches the decoder.
        var (pages, tail) = VorbisFuzzTests.Pages(File.ReadAllBytes(OggBuild.FixturePath("long-mono-8k-q3.ogg")));
        var random = new Random(31);
        for (var p = 0; p < pages.Count; p++)
        {
            // Header pages have granule 0; audio pages (whose packets end) more.
            if (pages[p].Granule <= 0 || (pages[p].Flags & TestPage.Continued) != 0)
            {
                continue;
            }

            var firsts = new HashSet<int>();
            var at = 0;
            var starts = true;
            foreach (var lace in pages[p].Lacing)
            {
                if (starts)
                {
                    firsts.Add(at);
                }

                at += lace;
                starts = lace < 255;
            }

            var body = pages[p].Body.ToArray();
            for (var flips = 0; flips < 40; flips++)
            {
                var i = random.Next(body.Length);
                if (!firsts.Contains(i))
                {
                    body[i] ^= (byte)(1 << random.Next(8));
                }
            }

            pages[p] = pages[p] with { Body = body };
        }

        var open = AudioOpener.Open([.. OggBuild.File(pages), .. tail], AudioOpenLimits.Default, CancellationToken.None);
        var source = Assert.IsType<AudioOpen.Opened>(open).Source;
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var voice = rig.Play(source);
        rig.Settle();
        var heard = rig.Pull((int)(source.Frames * 6) + 2000);
        Assert.All(heard, s => Assert.True(float.IsFinite(s) && Math.Abs(s) <= 1f, $"{s}"));
        rig.Pull(256);
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));

        // The damage was heard: the clean file sounds otherwise.
        using var clean = new Rig(new ScriptedOutputs().Then(48_000));
        clean.Play(Source("long-mono-8k-q3"));
        clean.Settle();
        Assert.NotEqual(clean.Pull(heard.Length / 2), heard);
    }

    [Fact]
    public void A_voice_whose_decoder_fails_fails_alone_and_the_vorbis_voice_beside_it_plays_on_exactly()
    {
        const int pull = 30_000;

        using var alone = new Rig(new ScriptedOutputs().Then(8_000));
        alone.Play(Source("long-mono-8k-q3"));
        alone.Settle();
        var expected = alone.Pull(pull);

        // A source whose decoder gives silence, then finds damage 5000 frames in.
        var faulty = new AudioSource(AudioFormat.Wav, 2, SampleRate.Of(8_000), 20_000, truncated: false, gapless: true,
            StereoFold.Stereo, 0, () => new FailingDecoder(failAt: 5000));
        using var both = new Rig(new ScriptedOutputs().Then(8_000));
        var good = both.Play(Source("long-mono-8k-q3"));
        var bad = both.Play(faulty);
        both.Settle();
        var heard = both.Pull(pull);

        Assert.Equal("Damaged here.", Assert.IsType<VoiceState.Failed>(both.Engine.State(bad)).Why);
        Assert.IsNotType<VoiceState.Failed>(both.Engine.State(good));
        Assert.Equal(expected, heard);
    }

    private sealed class FailingDecoder(int failAt) : IAudioDecoder
    {
        public int Channels => 2;

        public long Frames => 20_000;

        public long Position { get; private set; }

        public int Read(Span<float> into)
        {
            if (Position >= failAt)
            {
                throw new AudioFormatException("Damaged here.");
            }

            var frames = (int)Math.Min(into.Length / 2, failAt - Position);
            into[..(frames * 2)].Clear();
            Position += frames;
            return frames;
        }

        public void Seek(long frame) => Position = Math.Clamp(frame, 0, Frames);
    }
}
