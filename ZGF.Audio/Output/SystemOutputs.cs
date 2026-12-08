using ZGF.Audio.Output.CoreAudio;
using ZGF.Audio.Output.Wasapi;

namespace ZGF.Audio.Output;

/// <summary>This platform's output: Core Audio on macOS, WASAPI on Windows; none yet elsewhere.</summary>
internal static class SystemOutputs
{
    /// <summary>How long letting a device go may take before it is abandoned.</summary>
    private static readonly TimeSpan TeardownWait = TimeSpan.FromSeconds(2);

    /// <summary>How long opening or starting a device may take before it is abandoned: a Bluetooth device may take
    /// seconds.</summary>
    private static readonly TimeSpan AnswerWait = TimeSpan.FromSeconds(5);

    public static IOutputs ForThisPlatform()
    {
        if (OperatingSystem.IsMacOS())
        {
            return new CoreAudioOutputs(new CoreAudioCalls(), TeardownWait);
        }

        if (OperatingSystem.IsWindows())
        {
            return new WasapiOutputs(new WasapiCalls(), AnswerWait, TeardownWait);
        }

        return new NoOutputs("No audio output on this platform yet.");
    }
}
