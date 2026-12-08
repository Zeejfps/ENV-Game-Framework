using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;

namespace ZGF.Desktop.FilePicking;

/// <summary>Which of the three dialogs to run, and whether the file dialog takes several files.</summary>
internal enum LinuxChooser
{
    File,
    Files,
    Folder,
    SaveName,
}

/// <summary>
/// Linux file dialogs: the desktop's own through the XDG desktop portal
/// (<see cref="PortalFilePicker"/>), else the first of <c>zenity</c>, <c>kdialog</c> and
/// <c>yad</c> found on PATH. Most desktops ship a portal but not necessarily any of the three
/// tools; XFCE, for one, ships none of them.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class LinuxFilePicker : IFilePicker
{
    /// <summary>A command-line picker and the arguments to run it with.</summary>
    private sealed record Command(string Tool, string[] Args);

    private readonly Action<Action> _post;
    private readonly string _portalParent;
    private readonly string? _zenity;
    private readonly string? _kdialog;
    private readonly string? _yad;
    private int _pickerOpen;

    /// <param name="portalParent">The window the portal's dialog belongs to, in the portal's
    /// parent-window form (<c>x11:&lt;hex id&gt;</c>), or empty for none.</param>
    public LinuxFilePicker(Action<Action> post, string portalParent)
    {
        _post = post;
        _portalParent = portalParent;
        _zenity = FindOnPath("zenity");
        _kdialog = FindOnPath("kdialog");
        _yad = FindOnPath("yad");
    }

    public void PickFolder(string title, string? initialDirectory, Action<string> onPicked) =>
        Pick(title, LinuxChooser.Folder, initialDirectory, null, null, paths => onPicked(paths[0]), null);

    public void PickFile(string title, string? initialDirectory, IReadOnlyList<FileFilter>? filters, Action<string> onPicked) =>
        Pick(title, LinuxChooser.File, initialDirectory, null, filters, paths => onPicked(paths[0]), null);

    public void PickFiles(string title, string? initialDirectory, IReadOnlyList<FileFilter>? filters, Action<IReadOnlyList<string>> onPicked) =>
        Pick(title, LinuxChooser.Files, initialDirectory, null, filters, onPicked, null);

    public void PickSaveFile(
        string title,
        string? initialDirectory,
        string? suggestedFileName,
        IReadOnlyList<FileFilter>? filters,
        Action<string> onPicked,
        Action onCancelled) =>
        Pick(title, LinuxChooser.SaveName, initialDirectory, suggestedFileName, filters, paths => onPicked(paths[0]), onCancelled);

    /// <summary>Runs the dialog on a worker. <paramref name="onPicked"/> gets at least one path,
    /// and more than one only from <see cref="LinuxChooser.Files"/>.</summary>
    private void Pick(
        string title,
        LinuxChooser chooser,
        string? initialDirectory,
        string? suggestedFileName,
        IReadOnlyList<FileFilter>? filters,
        Action<IReadOnlyList<string>> onPicked,
        Action? onCancelled)
    {
        // The picker stays open until it exits — ignore Browse clicks made while one is up, but
        // tell a caller waiting to hear (onCancelled) that this one was not shown.
        if (Interlocked.CompareExchange(ref _pickerOpen, 1, 0) != 0)
        {
            if (onCancelled != null)
                _post(onCancelled);
            return;
        }

        // Either picker can be left open indefinitely. Waiting for it on the UI thread stalls the
        // event loop, so the window manager marks the app unresponsive and offers to kill it.
        // Wait on a worker and post the result back.
        Task.Run(() =>
        {
            try
            {
                var paths = PickBlocking(title, chooser, initialDirectory, suggestedFileName, filters);
                // A dialog for one path that somehow gave more is taken at its first.
                if (chooser != LinuxChooser.Files && paths.Count > 1)
                    paths = [paths[0]];
                if (chooser == LinuxChooser.SaveName && paths.Count > 0)
                    paths = [SaveFileNaming.ApplyDefaultExtension(paths[0], suggestedFileName)];

                if (paths.Count > 0)
                    _post(() => onPicked(paths));
                else if (onCancelled != null)
                    _post(onCancelled);
            }
            finally
            {
                Interlocked.Exchange(ref _pickerOpen, 0);
            }
        });
    }

    /// <summary>The chosen paths, none on cancel or when no picker could be shown.</summary>
    private IReadOnlyList<string> PickBlocking(
        string title,
        LinuxChooser chooser,
        string? initialDirectory,
        string? suggestedFileName,
        IReadOnlyList<FileFilter>? filters)
    {
        var outcome = PortalFilePicker.Pick(_portalParent, chooser, title, initialDirectory, suggestedFileName, filters);
        switch (outcome)
        {
            case PortalOutcome.Picked picked:
                return picked.Paths;
            case PortalOutcome.Cancelled:
                return [];
            case PortalOutcome.Unavailable unavailable:
                var command = BuildCommand(title, chooser, initialDirectory, suggestedFileName, filters);
                if (command == null)
                {
                    Console.WriteLine(
                        $"[FilePicker] No file dialog available: {unavailable.Reason}, and none of zenity, " +
                        $"kdialog or yad is installed. Title: {title}");
                    return [];
                }
                Console.WriteLine(
                    $"[FilePicker] Desktop portal unavailable ({unavailable.Reason}); using {Path.GetFileName(command.Tool)}.");
                return RunPicker(command);
            default:
                throw new InvalidOperationException($"Unhandled portal outcome {outcome}");
        }
    }

    /// <summary>The first installed command-line picker's command, or null when none is.</summary>
    private Command? BuildCommand(
        string title,
        LinuxChooser chooser,
        string? initialDirectory,
        string? suggestedFileName,
        IReadOnlyList<FileFilter>? filters)
    {
        // yad takes zenity's file options under --file rather than --file-selection.
        if (_zenity != null)
            return new Command(_zenity, ZenityArgs("--file-selection", title, chooser, initialDirectory, suggestedFileName, filters));
        if (_kdialog != null)
            return new Command(_kdialog, KdialogArgs(title, chooser, initialDirectory, suggestedFileName, filters));
        if (_yad != null)
            return new Command(_yad, ZenityArgs("--file", title, chooser, initialDirectory, suggestedFileName, filters));
        return null;
    }

    private static string[] ZenityArgs(
        string modeFlag,
        string title,
        LinuxChooser chooser,
        string? initialDirectory,
        string? suggestedFileName,
        IReadOnlyList<FileFilter>? filters)
    {
        var folder = chooser == LinuxChooser.Folder;
        var saving = chooser == LinuxChooser.SaveName;
        var hasStart = !string.IsNullOrEmpty(initialDirectory);

        List<string> args = [modeFlag, $"--title={title}"];
        if (folder) args.Add("--directory");
        if (chooser == LinuxChooser.Files)
        {
            // One path to a line, as one path is printed; '|', the default, is allowed in a name.
            args.Add("--multiple");
            args.Add("--separator=\n");
        }
        if (saving)
        {
            // --confirm-overwrite is a no-op on newer zenity, which always confirms; passing
            // it keeps older builds from silently clobbering.
            args.Add("--save");
            args.Add("--confirm-overwrite");
        }

        // A --filename ending in '/' is a starting directory; anything after it pre-fills the
        // name box, which is what a save dialog wants.
        if (hasStart || saving)
        {
            var start = hasStart ? initialDirectory!.TrimEnd('/') + "/" : "";
            args.Add($"--filename={start}{(saving ? suggestedFileName ?? "" : "")}");
        }
        if (!folder && filters != null)
        {
            // One repeatable "--file-filter=Name | *.a *.b" per group; shown as a dropdown.
            foreach (var filter in filters)
                args.Add($"--file-filter={filter.Name} | {string.Join(' ', filter.Patterns)}");
        }
        return [.. args];
    }

    private static string[] KdialogArgs(
        string title,
        LinuxChooser chooser,
        string? initialDirectory,
        string? suggestedFileName,
        IReadOnlyList<FileFilter>? filters)
    {
        // kdialog takes a start path positionally.
        var start = string.IsNullOrEmpty(initialDirectory) ? "." : initialDirectory;
        if (chooser == LinuxChooser.Folder)
            return ["--getexistingdirectory", start, "--title", title];

        var saving = chooser == LinuxChooser.SaveName;
        // kdialog takes the pre-filled name as part of the start path.
        if (saving && !string.IsNullOrEmpty(suggestedFileName))
            start = Path.Combine(start, suggestedFileName);

        List<string> args = [saving ? "--getsavefilename" : "--getopenfilename", start];
        if (filters != null && filters.Count > 0)
        {
            // kdialog (KF5+) takes Qt-style filters positionally after the start path:
            // newline-separated "Name (*.a *.b)" groups.
            var groups = new string[filters.Count];
            for (var i = 0; i < filters.Count; i++)
                groups[i] = $"{filters[i].Name} ({string.Join(' ', filters[i].Patterns)})";
            args.Add(string.Join('\n', groups));
        }
        args.Add("--title");
        args.Add(title);
        // Without --separate-output kdialog puts several paths on one line, split by spaces.
        if (chooser == LinuxChooser.Files)
            args.AddRange(["--multiple", "--separate-output"]);
        return [.. args];
    }

    /// <summary>The paths the tool printed, one to a line; none on cancel or failure.</summary>
    private static IReadOnlyList<string> RunPicker(Command command)
    {
        var toolName = Path.GetFileName(command.Tool);
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = command.Tool,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var arg in command.Args) psi.ArgumentList.Add(arg);

            using var process = Process.Start(psi);
            if (process == null) return [];

            // Read stderr concurrently: a tool that fills the stderr pipe while stdout is being
            // drained would otherwise block forever.
            var stderrTask = process.StandardError.ReadToEndAsync();
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = stderrTask.GetAwaiter().GetResult();
            process.WaitForExit();

            // Cancel returns a non-zero exit code with empty output for zenity, kdialog and yad.
            if (process.ExitCode != 0)
            {
                if (!string.IsNullOrWhiteSpace(stderr))
                    Console.WriteLine($"[FilePicker] {toolName} exited {process.ExitCode}: {stderr.Trim()}");
                return [];
            }

            return ChosenPaths.FromLines(stdout);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Console.WriteLine($"[FilePicker] {toolName} failed: {e.Message}");
            return [];
        }
    }

    private static string? FindOnPath(string exe)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) return null;
        foreach (var dir in path.Split(Path.PathSeparator))
        {
            if (dir.Length == 0) continue;
            var full = Path.Combine(dir, exe);
            if (File.Exists(full)) return full;
        }
        return null;
    }
}
