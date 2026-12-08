namespace ZGF.Desktop;

/// <summary>
/// Shows the OS-native file and folder dialogs. <see cref="NativeFilePicker.Create"/> makes the
/// one for the current OS.
/// </summary>
public interface IFilePicker
{
    /// <summary>
    /// Shows the OS folder picker without blocking the UI thread, then invokes
    /// <paramref name="onPicked"/> on the UI thread with the chosen path. Not invoked when the
    /// user cancels or no picker exists. Opens at <paramref name="initialDirectory"/> when it is
    /// a real folder; ignored otherwise.
    /// </summary>
    void PickFolder(string title, string? initialDirectory, Action<string> onPicked);

    /// <summary>
    /// Shows the OS file picker, following the same threading and cancel contract as
    /// <see cref="PickFolder"/>. Opens at <paramref name="initialDirectory"/> when it is a real
    /// folder; ignored otherwise. <paramref name="filters"/> restricts the visible files; null
    /// or empty shows everything. No OS adds an "All files" escape hatch on its own — append a
    /// <see cref="FileFilter"/> with pattern <c>*.*</c> if the user should be able to opt out.
    /// </summary>
    void PickFile(string title, string? initialDirectory, IReadOnlyList<FileFilter>? filters, Action<string> onPicked);

    /// <summary>
    /// Shows the OS file picker letting the user choose several files at once, as
    /// <see cref="PickFile"/> does in every other way. <paramref name="onPicked"/> gets every
    /// chosen path, at least one, in the order the dialog gives them.
    /// </summary>
    void PickFiles(string title, string? initialDirectory, IReadOnlyList<FileFilter>? filters, Action<IReadOnlyList<string>> onPicked);

    /// <summary>
    /// Shows the OS save dialog, following the same threading and cancel contract as
    /// <see cref="PickFolder"/>. <paramref name="suggestedFileName"/> pre-fills the name box and
    /// supplies the extension appended when the user types one without; pass null to leave both
    /// to the user. Filters are honoured where the platform can express them. Unlike the other
    /// pickers it always answers: <paramref name="onCancelled"/> runs, on the UI thread, when the
    /// user cancels, another picker is already open, or no dialog could be shown, so a caller
    /// waiting on the choice is never left waiting.
    /// </summary>
    /// <remarks>
    /// The chosen path usually does not exist yet — that is the point — so it is a destination to
    /// write to, not a file to read. Confirming an overwrite is the dialog's job on every
    /// platform, so a path that comes back has already been agreed to and callers should write to
    /// it without asking again.
    /// </remarks>
    void PickSaveFile(
        string title,
        string? initialDirectory,
        string? suggestedFileName,
        IReadOnlyList<FileFilter>? filters,
        Action<string> onPicked,
        Action onCancelled);
}
