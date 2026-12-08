namespace ZGF.Audio.Tests;

/// <summary>MP3 voices in the engine, stepped over scripted outputs: heard as decoded, and a gapless file looped
/// without a seam at its own rate and resampled.</summary>
public class Mp3EngineTests
{
    private static AudioSource Source(string name) =>
        Assert.IsType<AudioOpen.Opened>(AudioOpener.Open(Mp3Reference.File(name), AudioOpenLimits.Default,
            CancellationToken.None)).Source;

    private static float[] Decoded(string name) =>
        Mp3DecoderTests.ReadAll(Mp3DecoderTests.OpenFixture(name).Decoder, clamped: true);

    [Fact]
    public void An_mp3_voice_at_the_output_rate_is_heard_as_decoded_and_ends()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(44_100));
        var decoded = Decoded("sine-stereo-44k");
        var voice = rig.Play(Source("sine-stereo-44k"));
        rig.Settle();
        var heard = rig.Pull(decoded.Length / 2 + 1000);

        // Past the start's 5 ms fade it is the decode, sample for sample, then silence.
        Assert.Equal(decoded[480..], heard[480..decoded.Length]);
        Assert.All(heard[decoded.Length..], s => Assert.Equal(0f, s));
        rig.Pull(256);
        Assert.IsType<VoiceState.Ended>(rig.Engine.State(voice));
    }

    [Fact]
    public void A_looped_gapless_mp3_voice_runs_across_its_seam_without_a_gap()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(44_100));
        var decoded = Decoded("sine-stereo-44k");
        var frames = decoded.Length / 2;
        rig.Play(Source("sine-stereo-44k"), new PlayOptions { Loop = true });
        rig.Settle();
        var heard = rig.Pull(frames * 3 + 100);
        for (var i = 240; i < frames * 3 + 100; i++)
        {
            Assert.True(heard[i * 2] == decoded[i % frames * 2] && heard[i * 2 + 1] == decoded[i % frames * 2 + 1],
                $"frame {i}: {heard[i * 2]} not {decoded[i % frames * 2]}");
        }
    }

    [Fact]
    public void A_looped_mp3_voice_resampled_sounds_as_its_loops_laid_end_to_end()
    {
        var decoded = Decoded("noise-mono-22k");
        var frames = decoded.Length;
        var outputFrames = (int)((long)frames * 3 * 48_000 / 22_050) - 2000;

        using var looped = new Rig(new ScriptedOutputs().Then(48_000));
        looped.Play(Source("noise-mono-22k"), new PlayOptions { Loop = true });
        looped.Settle();
        var heard = looped.Pull(outputFrames);

        using var laid = new Rig(new ScriptedOutputs().Then(48_000));
        laid.Play(Wav.Open(Wav.Float32(22_050, 1, [.. decoded, .. decoded, .. decoded])));
        laid.Settle();
        var expected = laid.Pull(outputFrames);

        Assert.Equal(expected, heard);
    }

    [Fact]
    public void A_seek_in_an_mp3_voice_is_heard_from_its_target()
    {
        using var rig = new Rig(new ScriptedOutputs().Then(48_000));
        var decoded = Decoded("sweep-stereo-48k-v2");
        var voice = rig.Play(Source("sweep-stereo-48k-v2"), new PlayOptions { StartAt = TimeSpan.FromSeconds(0.2) });
        rig.Settle();
        var heard = rig.Pull(4000);
        Assert.Equal(decoded.AsSpan(9600 * 2 + 480, 3000).ToArray(), heard.AsSpan(480, 3000).ToArray());
        Assert.IsType<VoiceState.Playing>(rig.Engine.State(voice));
    }
}
