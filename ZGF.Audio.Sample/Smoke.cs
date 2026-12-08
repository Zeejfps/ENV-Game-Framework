using System.Diagnostics;

namespace ZGF.Audio.Sample;

/// <summary><c>--smoke [file]</c>: plays a half-second tone, or the file (a WAV, an Ogg Vorbis or an MP3), to its end and
/// exits 0, with no window. Where there is no device (CI), saying so is a pass once the sound has opened and started; a
/// sound that doesn't open, a voice that fails, or one that doesn't end in time, is not.</summary>
internal static class Smoke
{
    public static int Run(bool silent, string? file)
    {
        using var audio = AudioEngine.Start(new AudioEngineOptions { Output = silent ? OutputChoice.None : OutputChoice.System });
        byte[] bytes;
        if (file == null)
        {
            bytes = Tone.Wav(440, TimeSpan.FromSeconds(0.5));
        }
        else
        {
            switch (FileRead.Bounded(file, audio.Opener.Limits.MostBytes))
            {
                case FileRead.Read read:
                    bytes = read.Bytes;
                    break;
                case FileRead.TooLarge:
                    Console.Error.WriteLine($"{file} is larger than the opener takes ({audio.Opener.Limits.MostBytes} bytes).");
                    return 1;
                case FileRead.Unreadable unreadable:
                    Console.Error.WriteLine($"{file} can't be read: {unreadable.Why}");
                    return 1;
                default:
                    throw new InvalidOperationException("Unknown file read.");
            }
        }

        var opened = audio.Opener.OpenAsync(bytes).GetAwaiter().GetResult();
        if (opened is not AudioOpen.Opened ok)
        {
            Console.Error.WriteLine($"{file ?? "The tone"} didn't open: {opened}");
            return 1;
        }

        Console.WriteLine($"opened: {ok.Source.Format}, {ok.Source.Channels} ch, {ok.Source.Rate.Hertz} Hz, {ok.Source.Duration}");

        if (audio.Play(ok.Source) is not PlayResult.Started started)
        {
            Console.Error.WriteLine("The tone didn't start.");
            return 1;
        }

        var clock = Stopwatch.StartNew();
        AudioOutputState? said = null;
        while (clock.Elapsed < ok.Source.Duration + TimeSpan.FromSeconds(5))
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
