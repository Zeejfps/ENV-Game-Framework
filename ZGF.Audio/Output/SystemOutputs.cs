using ZGF.Audio.Output.CoreAudio;

namespace ZGF.Audio.Output;

/// <summary>This platform's output: Core Audio on macOS; none yet elsewhere.</summary>
internal static class SystemOutputs
{
    /// <summary>How long letting a device go may take before it is abandoned.</summary>
    private static readonly TimeSpan TeardownWait = TimeSpan.FromSeconds(2);

    public static IOutputs ForThisPlatform()
    {
        if (OperatingSystem.IsMacOS())
        {
            return new CoreAudioOutputs(new CoreAudioCalls(), TeardownWait);
        }

        return new NoOutputs("No audio output on this platform yet.");
    }
}
