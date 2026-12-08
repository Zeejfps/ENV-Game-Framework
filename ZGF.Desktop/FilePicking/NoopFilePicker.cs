namespace ZGF.Desktop;

/// <summary>
/// Fallback <see cref="IFilePicker"/> for platforms without a native picker. Logs the request
/// and never invokes the picked callback (a save's cancel runs at once), so a Browse button is a harmless no-op rather than a crash.
/// </summary>
public sealed class NoopFilePicker : IFilePicker
{
    public void PickFolder(string title, string? initialDirectory, Action<string> onPicked) =>
        Console.WriteLine($"[FilePicker] No native folder picker for this OS. Title: {title}");

    public void PickFile(string title, string? initialDirectory, IReadOnlyList<FileFilter>? filters, Action<string> onPicked) =>
        Console.WriteLine($"[FilePicker] No native file picker for this OS. Title: {title}");

    public void PickFiles(string title, string? initialDirectory, IReadOnlyList<FileFilter>? filters, Action<IReadOnlyList<string>> onPicked) =>
        Console.WriteLine($"[FilePicker] No native file picker for this OS. Title: {title}");

    public void PickSaveFile(
        string title,
        string? initialDirectory,
        string? suggestedFileName,
        IReadOnlyList<FileFilter>? filters,
        Action<string> onPicked,
        Action onCancelled)
    {
        Console.WriteLine($"[FilePicker] No native save dialog for this OS. Title: {title}");
        onCancelled();
    }
}
