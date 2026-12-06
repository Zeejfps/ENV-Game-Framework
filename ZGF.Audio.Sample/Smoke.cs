using System.Diagnostics;

namespace ZGF.Audio.Sample;

/// <summary><c>--smoke</c>: plays a half-second tone to its end and exits 0, with no window. Where there is no device
/// (CI), saying so is a pass; a voice that fails, or doesn't end in time, is not.</summary>
internal static class Smoke
{
    public static int Run(bool silent)
    {
        using var audio = AudioEngine.Start(new AudioEngineOptions { Output = silent ? OutputChoice.None : OutputChoice.System });
        var opened = audio.Opener.OpenAsync(Tone.Wav(440, TimeSpan.FromSeconds(0.5))).GetAwaiter().GetResult();
        if (opened is not AudioOpen.Opened ok)
        {
            Console.Error.WriteLine($"The tone didn't open: {opened}");
            return 1;
        }

        if (audio.Play(ok.Source) is not PlayResult.Started started)
        {
            Console.Error.WriteLine("The tone didn't start.");
            return 1;
        }

        var clock = Stopwatch.StartNew();
        AudioOutputState? said = null;
        while (clock.Elapsed < TimeSpan.FromSeconds(5))
        {
            audio.Update();
            if (audio.Output != said)
            {
                said = audio.Output;
                Console.WriteLine($"output: {said}");
            }

            switch (audio.State(started.Voice))
            {
                case VoiceState.Ended:
                    Console.WriteLine($"ended after {clock.Elapsed.TotalSeconds:0.00} s; {audio.Counters}");
                    return 0;
                case VoiceState.Failed failed:
                    Console.Error.WriteLine($"failed: {failed.Why}");
                    return 1;
                case VoiceState.Gone:
                    Console.Error.WriteLine("The voice is gone.");
                    return 1;
                case VoiceState.Starting or VoiceState.Playing or VoiceState.Paused or VoiceState.Seeking:
                    break;
                default:
                    throw new InvalidOperationException("Unknown voice state.");
            }

            if (audio.Output is AudioOutputState.NoDevice none)
            {
                Console.WriteLine($"no device here ({none.Why}): nothing to play to, which is a pass");
                return 0;
            }

            Thread.Sleep(10);
        }

        Console.Error.WriteLine($"The tone didn't end within 5 s: {audio.Output}, {audio.Counters}");
        return 1;
    }
}
