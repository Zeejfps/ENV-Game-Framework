namespace ZGF.Audio.Output;

/// <summary>The system's outputs: none yet (they come with the platform outputs, one at a time).</summary>
internal static class SystemOutputs
{
    public static IOutputs ForThisPlatform()
    {
        return new NoOutputs("No audio output on this platform yet.");
    }
}
