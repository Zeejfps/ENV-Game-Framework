using ZGF.Audio;
using ZGF.Audio.Sample;
using ZGF.Desktop;
using ZGF.Gui.Immediate;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--smoke"))
        {
            var file = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
            return Smoke.Run(silent: args.Contains("--none"), file);
        }

        using var audio = AudioEngine.Start(new AudioEngineOptions
        {
            Output = args.Contains("--none") ? OutputChoice.None : OutputChoice.System,
        });
        var host = new ImmediateGuiAppHost<DefaultUiState>(
            new AudioApp(audio),
            new StartupConfig { WindowWidth = 620, WindowHeight = 640, WindowTitle = "ZGF Audio" },
            RenderBackendKind.Auto,
            automation: null);
        host.Run();
        return 0;
    }
}
