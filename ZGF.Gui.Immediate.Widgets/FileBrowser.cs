using System.Globalization;
using ZGF.Desktop;
using ZGF.Svg;

namespace ZGF.Gui.Immediate.Widgets;

/// <summary>What a <see cref="FileBrowser"/> is opened for: a file to open, of <see cref="Extensions"/> (any file with none),
/// or a place and name to save one under, suggested <see cref="SuggestedName"/>, given the first of
/// <see cref="Extensions"/> when typed with none. Each is <see cref="Title"/>d in the app's words.</summary>
public abstract record FileBrowserRequest(string Title, IReadOnlyList<string> Extensions)
{
    public sealed record Open(string Title, IReadOnlyList<string> Extensions) : FileBrowserRequest(Title, Extensions);

    public sealed record Save(string Title, string SuggestedName, IReadOnlyList<string> Extensions) : FileBrowserRequest(Title, Extensions);
}

/// <summary>How a <see cref="FileBrowser"/> ended: a file picked, to open or to save to (whose overwriting was asked), or
/// nothing, cancelled.</summary>
public abstract record FileBrowserResult
{
    private FileBrowserResult()
    {
    }

    public sealed record Picked(string Path) : FileBrowserResult;

    public sealed record Cancelled : FileBrowserResult
    {
        public static Cancelled Instance { get; } = new();
    }
}

/// <summary>The words a <see cref="FileBrowser"/> shows, in the app's language: the places' names, its buttons, the hints of
/// what the pad's B does, what an empty or unreadable folder says, and the question before a file is saved over.</summary>
public sealed record FileBrowserWords(
    string Pictures,
    string Downloads,
    string Documents,
    string Desktop,
    string Home,
    string Up,
    string Back,
    string Cancel,
    string Save,
    string FileName,
    string Empty,
    string Unreadable,
    Func<string, string> ReplaceTitle,
    string ReplaceBody,
    string Replace);

/// <summary>How large a <see cref="FileBrowser"/> is drawn, in points: rows <see cref="RowHeight"/> tall, names at
/// <see cref="FontSize"/> and details at <see cref="DetailSize"/>, <see cref="Gap"/> between parts, the places
/// <see cref="PlacesWidth"/> wide, and the panel kept <see cref="Inset"/> from the window's sides and top and
/// <see cref="BottomInset"/> from its bottom, as for a footer of the pad's prompts. With a <see cref="PreviewSize"/>, a file
/// to open is previewed beside the list that many points across, its size and when it changed under it rather than on its
/// row.</summary>
public sealed record FileBrowserLook(float RowHeight, float FontSize, float DetailSize, float Gap, float PlacesWidth, float Inset,
    float BottomInset = 0f, float PreviewSize = 0f);

/// <summary>A file or folder listed: its name and full path, and for a file its size and when it last changed.</summary>
public sealed record FileEntry(string Name, string Path, bool IsFolder, long Size, DateTime Modified);

/// <summary>What a folder holds as far as can be read: its entries, or why it could not be read.</summary>
public abstract record FileListing
{
    private FileListing()
    {
    }

    public sealed record Listed(IReadOnlyList<FileEntry> Entries) : FileListing;

    public sealed record Unreadable(string Why) : FileListing;

    /// <summary>What <paramref name="folder"/> holds, every entry of it: its folders, then the files ending in one of
    /// <paramref name="extensions"/> (any with none), each by name, hidden ones left out. It may take long on a huge folder,
    /// so a <see cref="FileBrowser"/> reads it off the UI thread.</summary>
    public static FileListing Of(string folder, IReadOnlyList<string> extensions)
    {
        try
        {
            var info = new DirectoryInfo(folder);
            var folders = new List<FileEntry>();
            var files = new List<FileEntry>();
            foreach (var item in info.EnumerateFileSystemInfos())
            {
                if (item.Name.StartsWith('.') || (item.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                    continue;
                if (item is DirectoryInfo)
                    folders.Add(new FileEntry(item.Name, item.FullName, true, 0, item.LastWriteTime));
                else if (item is FileInfo file && Matches(file.Name, extensions))
                    files.Add(new FileEntry(file.Name, file.FullName, false, file.Length, file.LastWriteTime));
            }
            var byName = StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
            folders.Sort((a, b) => byName.Compare(a.Name, b.Name));
            files.Sort((a, b) => byName.Compare(a.Name, b.Name));
            return new Listed([.. folders, .. files]);
        }
        catch (IOException e)
        {
            return new Unreadable(e.Message);
        }
        catch (UnauthorizedAccessException e)
        {
            return new Unreadable(e.Message);
        }
        catch (System.Security.SecurityException e)
        {
            return new Unreadable(e.Message);
        }
    }

    /// <summary>Whether <paramref name="name"/> ends in one of <paramref name="extensions"/>, case aside; any name with none.</summary>
    public static bool Matches(string name, IReadOnlyList<string> extensions) =>
        extensions.Count == 0 || extensions.Any(extension => name.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// A file browser the app draws in its own window, for a window that is the only one shown (a Steam Deck's Game Mode), where
/// the system's file dialogs, windows of their own, cannot be: a modal over everything, its places down the side
/// (<see cref="FilePlaces"/>: Pictures, Downloads, Documents, the desktop, home and the drives, each of Windows' too), and the folder open,
/// its folders then its files of the kinds asked for, a row each with a picture where the app gives one
/// (<c>thumbnailOf</c>, an image id it set) or a mark. Up goes to the folder holding it. The pad, a pointer and a touch work
/// alike: A or a press opens a folder or picks a file; B goes back to the folder before, and with none, cancels, each hinted.
/// To save (<see cref="FileBrowserRequest.Save"/>), a field holds the file's name, typed through <see cref="Ui.TextEntry"/>
/// where it is set, and a file pressed puts its name there; Save asks first before a file is saved over. Each folder is read
/// off the UI thread, every entry of it, a spinner standing in meanwhile. Hold one per use;
/// <see cref="Render"/> draws it each frame and says once how it ended.
/// </summary>
public sealed class FileBrowser
{
    private const string Id = "file-browser";

    private readonly List<string> _history = new();
    private readonly Func<string, IReadOnlyList<string>, FileListing> _read;
    private Task<FileListing>? _reading;
    private string _name;
    private string? _replacing;
    private bool _focusList = true;

    /// <summary>The file whose row last had focus in the folder open, which the preview shows.</summary>
    private FileEntry? _previewed;

    /// <param name="request">What it is for.</param>
    /// <param name="places">The places down its side; it opens in the first unless <paramref name="start"/> is given.</param>
    /// <param name="start">The folder to open in, as the one a file was last picked from.</param>
    /// <param name="read">Reads a folder, off the UI thread: <see cref="FileListing.Of"/> unless a test gives another.</param>
    public FileBrowser(FileBrowserRequest request, IReadOnlyList<FilePlace> places, string? start = null,
        Func<string, IReadOnlyList<string>, FileListing>? read = null)
    {
        _read = read ?? FileListing.Of;
        Request = request;
        Places = places;
        Folder = start ?? (places.Count > 0 ? places[0].Path : Directory.GetCurrentDirectory());
        _name = request is FileBrowserRequest.Save save ? save.SuggestedName : "";
    }

    public FileBrowserRequest Request { get; }

    public IReadOnlyList<FilePlace> Places { get; }

    /// <summary>The folder open.</summary>
    public string Folder { get; private set; }

    /// <summary>The name a file will be saved under, as typed.</summary>
    public string Name => _name;

    /// <summary>What the folder open holds, read once each time it opens, off the UI thread, every entry of it; null while it
    /// is still being read.</summary>
    public FileListing? Listing
    {
        get
        {
            if (_reading == null)
            {
                var folder = Folder;
                var extensions = Request.Extensions;
                _reading = Task.Run(() => _read(folder, extensions));
            }
            return _reading.IsCompletedSuccessfully ? _reading.Result
                : _reading.IsFaulted ? new FileListing.Unreadable(_reading.Exception?.GetBaseException().Message ?? "")
                : null;
        }
    }

    /// <summary>The folder before, which B goes back to; null at the first.</summary>
    public string? Previous => _history.Count > 0 ? _history[^1] : null;

    /// <summary>Opens <paramref name="folder"/>, the one open kept to go back to.</summary>
    public void Open(string folder)
    {
        if (folder == Folder)
            return;
        _history.Add(Folder);
        Show(folder);
    }

    /// <summary>Opens the folder holding the one open; nothing at a drive's root.</summary>
    public void Up()
    {
        var parent = Directory.GetParent(Folder);
        if (parent != null)
            Open(parent.FullName);
    }

    /// <summary>Goes back to the folder open before; false with none.</summary>
    public bool Back()
    {
        if (_history.Count == 0)
            return false;
        var previous = _history[^1];
        _history.RemoveAt(_history.Count - 1);
        Show(previous);
        return true;
    }

    private void Show(string folder)
    {
        Folder = folder;
        _reading = null;
        _focusList = true;
        _previewed = null;
    }

    /// <summary>Puts <paramref name="name"/> in the field naming the file to save.</summary>
    public void Rename(string name) => _name = name;

    /// <summary>Where a file named <paramref name="typed"/> is saved in <paramref name="folder"/>: the name trimmed, given the
    /// first of <paramref name="extensions"/> when it ends in none of them; null for no name, or one no file can have.</summary>
    public static string? SavePath(string folder, string typed, IReadOnlyList<string> extensions)
    {
        var name = typed.Trim();
        if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny(['/', '\\']) >= 0)
            return null;
        if (extensions.Count > 0 && !FileListing.Matches(name, extensions))
            name += extensions[0];
        return Path.Combine(folder, name);
    }

    /// <summary>Draws it over everything; how it ended, once, or null while it is open. <paramref name="previewOf"/> gives the
    /// image of the file previewed (<see cref="FileBrowserLook.PreviewSize"/>), as large as that, else its row's picture is.</summary>
    public FileBrowserResult? Render(Ui ui, FileBrowserLook look, FileBrowserWords words, Func<FileEntry, string?>? thumbnailOf = null,
        Func<FileEntry, string?>? previewOf = null)
    {
        FileBrowserResult? result = null;
        var theme = ui.Theme;
        using (ui.UniqueId(ui.GetId(Id)))
        {
            var modalId = ui.GetId("modal");
            using (ui.Modal(modalId, new Box
            {
                Background = theme.Scrim,
                Padding = new Spacing(look.Inset, look.Inset, look.Inset, look.BottomInset + look.Inset),
            }))
            {
                if (_replacing == null && ui.InTopLayer && !ui.WantsTextInput)
                {
                    ui.Hint(GamepadButton.B, Previous != null ? words.Back : words.Cancel);
                    if (ui.Input.TakeCancel() && !Back())
                        result = FileBrowserResult.Cancelled.Instance;
                }
                using (ui.Column(ui.GetId("panel"), new Box
                {
                    Width = Sizing.Grow(),
                    Height = Sizing.Grow(),
                    Padding = new Spacing(look.Gap),
                    Gap = look.Gap,
                    Background = theme.Surface,
                    BorderColor = theme.Border,
                    BorderWidth = theme.BorderWidth,
                    Radius = theme.PopupRadius,
                }))
                {
                    ui.Text(Request.Title, color: theme.Text, size: look.FontSize * 1.25f, bold: true);
                    using (ui.Row(new Box { Width = Sizing.Grow(), Height = Sizing.Grow(), Gap = look.Gap, AlignY = Align.Start }))
                    {
                        PlacesColumn(ui, look, words);
                        using (ui.Column(new Box { Width = Sizing.Grow(), Height = Sizing.Grow(), Gap = look.Gap / 2f }))
                        {
                            PathRow(ui, look, words);
                            result = List(ui, look, words, thumbnailOf) ?? result;
                        }
                        if (Previews(look))
                            Preview(ui, look, previewOf ?? thumbnailOf);
                    }
                    result = Actions(ui, look, words) ?? result;
                }
                result = Replace(ui, look, words) ?? result;
            }
        }
        return result;
    }

    private void PlacesColumn(Ui ui, FileBrowserLook look, FileBrowserWords words)
    {
        using var places = ui.Column(new Box { Width = Sizing.Fixed(look.PlacesWidth), Gap = look.Gap / 4f });
        using var group = ui.FocusGroup("places");
        var current = PlaceOf(Folder);
        foreach (var place in Places)
        {
            var at = place == current;
            using (ui.Id(place.Path))
            {
                if (Row(ui, "place", PlaceName(place, words), null, place.Kind == FilePlaceKind.Drive ? Drive : FolderGlyph, null, at, look))
                    Open(place.Path);
            }
        }
    }

    /// <summary>The place <paramref name="folder"/> is in: the one holding it most closely, as Pictures under home is Pictures
    /// rather than home; null for a folder in none.</summary>
    public FilePlace? PlaceOf(string folder) => Places
        .Where(place => folder == place.Path
            || folder.StartsWith(place.Path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        .MaxBy(place => place.Path.Length);

    private static string PlaceName(FilePlace place, FileBrowserWords words) => place.Kind switch
    {
        FilePlaceKind.Pictures => words.Pictures,
        FilePlaceKind.Downloads => words.Downloads,
        FilePlaceKind.Documents => words.Documents,
        FilePlaceKind.Desktop => words.Desktop,
        FilePlaceKind.Home => words.Home,
        FilePlaceKind.Drive => place.VolumeName,
        _ => throw new ArgumentOutOfRangeException(nameof(place), place.Kind, null),
    };

    /// <summary>How <paramref name="folder"/> is shown over the list: from the place it is in, by the place's name, its last
    /// two folders under it after an ellipsis when there are more, each after a ›; a folder in no place as it is.</summary>
    public string PathShown(string folder, FileBrowserWords words)
    {
        var place = PlaceOf(folder);
        if (place == null)
            return folder;
        var under = folder.Length > place.Path.Length ? folder[place.Path.Length..] : "";
        var parts = under.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        string[] shown = parts.Length > 2 ? ["…", parts[^2], parts[^1]] : parts;
        return string.Join(" › ", [PlaceName(place, words), .. shown]);
    }

    /// <summary>Whether a file is previewed beside the list: for a file to open, at a size the look gives.</summary>
    private bool Previews(FileBrowserLook look) => look.PreviewSize > 0f && Request is FileBrowserRequest.Open;

    /// <summary>The file whose row had focus last, large, its name and its size and when it changed under it; a mark for one
    /// with no picture, and nothing before any had focus.</summary>
    private void Preview(Ui ui, FileBrowserLook look, Func<FileEntry, string?>? imageOf)
    {
        var theme = ui.Theme;
        var side = look.PreviewSize;
        // Level with the list, under the folder's row.
        using var column = ui.Column(ui.GetId("preview"), new Box
        {
            Width = Sizing.Fixed(side),
            Gap = look.Gap / 2f,
            Padding = new Spacing(0f, look.RowHeight + look.Gap / 2f, 0f, 0f),
        });
        var entry = _previewed;
        using (ui.Box(new Box
        {
            Width = Sizing.Fixed(side),
            Height = Sizing.Fixed(side),
            Radius = theme.CornerRadius,
            Clip = true,
            Background = theme.Control,
            AlignX = Align.Center,
            AlignY = Align.Center,
        }))
        {
            var image = entry == null ? null : imageOf?.Invoke(entry);
            if (image != null)
                ui.Image(image, side, side);
            else if (entry != null)
                ui.Glyph(FileGlyph, theme.TextMuted, side / 4f, new Box { Width = Sizing.Fit(side / 4f), Height = side / 4f });
        }
        if (entry == null)
            return;
        ui.Text(entry.Name, new Box { Width = Sizing.Grow() }, color: theme.Text, size: look.FontSize, bold: true, wrap: true, maxLines: 2);
        var culture = CultureInfo.CurrentCulture;
        ui.Text(Size(entry.Size) + " · " + entry.Modified.ToString("d", culture), new Box { Width = Sizing.Grow() }, color: theme.TextMuted,
            size: look.DetailSize);
    }

    /// <summary>The folder open and Up.</summary>
    private void PathRow(Ui ui, FileBrowserLook look, FileBrowserWords words)
    {
        var theme = ui.Theme;
        using (ui.Row(new Box { Width = Sizing.Grow(), Height = Sizing.Fixed(look.RowHeight), Gap = look.Gap, AlignY = Align.Center }))
        {
            var up = ui.ButtonBehavior("up", enabled: Directory.GetParent(Folder) != null);
            using (ui.Row(up.Id, new Box
            {
                Width = Sizing.Fit(),
                Height = Sizing.Fixed(look.RowHeight),
                Padding = new Spacing(look.Gap, 0f),
                Gap = look.Gap / 2f,
                AlignY = Align.Center,
                Radius = theme.CornerRadius,
                Background = up.Hovered || up.Down ? theme.SurfaceRaised : theme.Control,
            }))
            {
                var color = up.Availability == ButtonAvailability.Enabled ? theme.Text : theme.TextDisabled;
                ui.Glyph(UpGlyph, color, look.FontSize, new Box { Width = Sizing.Fit(look.FontSize), Height = look.FontSize });
                ui.Text(words.Up, color: color, size: look.FontSize);
                if (up.FocusVisible)
                    ui.FocusRing(theme.CornerRadius);
            }
            ui.Semantics(up.Id, SemanticRole.Button, words.Up, up.Availability == ButtonAvailability.Enabled ? SemanticStates.None : SemanticStates.Disabled);
            if (up.Activated)
                Up();
            ui.Text(PathShown(Folder, words), new Box { Width = Sizing.Grow() }, color: theme.TextMuted, size: look.DetailSize, overflow: TextOverflow.Ellipsis);
        }
    }

    /// <summary>The folder's entries, a row each; a file picked to open, if one was.</summary>
    private FileBrowserResult? List(Ui ui, FileBrowserLook look, FileBrowserWords words, Func<FileEntry, string?>? thumbnailOf)
    {
        var theme = ui.Theme;
        var listId = ui.GetId("list");
        var groupId = ui.GetId("entries");
        switch (Listing)
        {
            case null:
                // Still being read: a frame comes again soon, as nothing else would ask for one.
                using (ui.Row(new Box { Width = Sizing.Grow(), Height = Sizing.Fixed(look.RowHeight), AlignX = Align.Center, AlignY = Align.Center }))
                    ui.Spinner(theme.Surface, look.FontSize * 1.5f, theme.TextMuted);
                ui.RequestUpdateIn(0.05);
                return null;
            case FileListing.Unreadable:
                ui.Text(words.Unreadable, color: theme.TextMuted, size: look.FontSize);
                _focusList = false;
                return null;
            case FileListing.Listed listed:
                var entries = listed.Entries;
                if (entries.Count == 0)
                {
                    ui.Text(words.Empty, color: theme.TextMuted, size: look.FontSize);
                    _focusList = false;
                    return null;
                }
                if (_focusList)
                {
                    _focusList = false;
                    ui.ScrollTo(listId, 0f, 0f);
                    ui.FocusInto(groupId, remembered: false);
                }
                FileBrowserResult? picked = null;
                var offset = ui.ScrollOffset(listId).Y;
                // Inset by the focus ring's reach, so the ring of a row standing outside it shows whole inside the list's clip.
                var reach = theme.FocusRingReach;
                using (var list = ui.VirtualScroll(listId, entries.Count, look.RowHeight + look.Gap / 4f, ref offset,
                           new Box { Width = Sizing.Grow(), Height = Sizing.Grow(), Padding = reach > 0f ? new Spacing(reach) : null }))
                using (ui.FocusGroup(groupId))
                {
                    for (var i = list.First; i < list.End; i++)
                    {
                        var entry = entries[i];
                        using (ui.Id(entry.Name))
                        using (ui.Column(new Box { Width = Sizing.Grow(), Height = Sizing.Fixed(look.RowHeight + look.Gap / 4f) }))
                        {
                            var detail = entry.IsFolder || Previews(look) ? null : Size(entry.Size);
                            var thumbnail = entry.IsFolder ? null : thumbnailOf?.Invoke(entry);
                            var pressed = Row(ui, "entry", entry.Name, detail, entry.IsFolder ? FolderGlyph : FileGlyph, thumbnail, false, look,
                                out var focused);
                            if (focused && !entry.IsFolder)
                                _previewed = entry;
                            if (!pressed)
                                continue;
                            if (entry.IsFolder)
                                Open(entry.Path);
                            else if (Request is FileBrowserRequest.Save)
                                _name = entry.Name;
                            else
                                picked = new FileBrowserResult.Picked(entry.Path);
                        }
                    }
                }
                return picked;
            default:
                throw new ArgumentOutOfRangeException(nameof(look), Listing, null);
        }
    }

    /// <summary>A row a pad, a pointer and a touch press alike: a picture or a mark, a name and its detail, lit while
    /// <paramref name="current"/>; whether it was pressed.</summary>
    private static bool Row(Ui ui, string id, string name, string? detail, IconGlyph glyph, string? image, bool current, FileBrowserLook look) =>
        Row(ui, id, name, detail, glyph, image, current, look, out _);

    /// <inheritdoc cref="Row(Ui, string, string, string?, IconGlyph, string?, bool, FileBrowserLook)"/>
    /// <param name="focused">Whether the row has focus.</param>
    private static bool Row(Ui ui, string id, string name, string? detail, IconGlyph glyph, string? image, bool current, FileBrowserLook look,
        out bool focused)
    {
        var theme = ui.Theme;
        var state = ui.ButtonBehavior(id);
        focused = ui.HasFocus(state.Id);
        var side = look.RowHeight - look.Gap / 2f;
        using (ui.Row(state.Id, new Box
        {
            Width = Sizing.Grow(),
            Height = Sizing.Fixed(look.RowHeight),
            Padding = new Spacing(look.Gap / 2f, 0f),
            Gap = look.Gap / 2f,
            AlignY = Align.Center,
            Radius = theme.CornerRadius,
            Background = current || state.Down ? theme.SurfaceRaised : state.Hovered ? theme.Control : 0u,
        }))
        {
            if (image != null)
                ui.Image(image, side, side, new Box { Radius = theme.CornerRadius / 2f, Clip = true });
            else
                using (ui.Row(new Box { Width = Sizing.Fixed(side), Height = Sizing.Fixed(side), AlignX = Align.Center, AlignY = Align.Center }))
                    ui.Glyph(glyph, theme.TextMuted, look.FontSize * 1.2f, new Box { Width = Sizing.Fit(look.FontSize * 1.2f), Height = look.FontSize * 1.2f });
            ui.Text(name, new Box { Width = Sizing.Grow() }, color: theme.Text, size: look.FontSize, bold: current, overflow: TextOverflow.Ellipsis);
            if (detail != null)
                ui.Text(detail, color: theme.TextMuted, size: look.DetailSize);
            if (state.FocusVisible)
                ui.FocusRing(theme.CornerRadius);
        }
        ui.Semantics(state.Id, SemanticRole.Button, name, SemanticStates.None);
        return state.Activated;
    }

    /// <summary>A file's size as people read one.</summary>
    public static string Size(long bytes)
    {
        var culture = CultureInfo.CurrentCulture;
        if (bytes < 1024)
            return bytes.ToString(culture) + " B";
        if (bytes < 1024 * 1024)
            return (bytes / 1024.0).ToString("0", culture) + " KB";
        return (bytes / (1024.0 * 1024.0)).ToString("0.0", culture) + " MB";
    }

    /// <summary>Cancel, and to save, the name's field and Save; what was chosen, if anything.</summary>
    private FileBrowserResult? Actions(Ui ui, FileBrowserLook look, FileBrowserWords words)
    {
        FileBrowserResult? result = null;
        using (ui.FocusGroup("actions"))
        using (ui.Row(new Box { Width = Sizing.Grow(), Gap = look.Gap, AlignY = Align.Center }))
        {
            string? path = null;
            var submitted = false;
            if (Request is FileBrowserRequest.Save)
            {
                submitted = ui.TextField("name", ref _name, words.FileName, width: Sizing.Grow(), entryKind: TextEntryKind.Name, maxLength: 255);
                path = SavePath(Folder, _name, Request.Extensions);
            }
            else
                ui.Spacer();
            if (ui.Button(words.Cancel, id: "cancel", variant: ButtonVariant.Ghost))
                result = FileBrowserResult.Cancelled.Instance;
            if (Request is FileBrowserRequest.Save
                && (ui.Button(words.Save, id: "save", enabled: path != null, variant: ButtonVariant.Primary) || submitted) && path != null)
            {
                if (File.Exists(path))
                    _replacing = path;
                else
                    result = new FileBrowserResult.Picked(path);
            }
        }
        return result;
    }

    /// <summary>The question before a file is saved over; the file to save to once Replace is pressed.</summary>
    private FileBrowserResult? Replace(Ui ui, FileBrowserLook look, FileBrowserWords words)
    {
        var replacing = _replacing;
        var open = replacing != null;
        FileBrowserResult? result = null;
        using (var dialog = ui.Dialog("replace", replacing == null ? "" : words.ReplaceTitle(Path.GetFileName(replacing)), ref open,
                   new Box { Width = Sizing.Fixed(MathF.Min(ui.Width - look.Inset * 2f, look.RowHeight * 12f)) }))
        {
            if (dialog.IsOpen && replacing != null)
            {
                ui.Text(words.ReplaceBody, new Box { Width = Sizing.Grow() }, color: ui.Theme.TextMuted, size: look.FontSize, wrap: true);
                using (ui.DialogActions())
                {
                    if (ui.Button(words.Cancel, id: "replace-cancel", variant: ButtonVariant.Ghost))
                        open = false;
                    if (ui.Button(words.Replace, id: "replace-confirm", variant: ButtonVariant.Primary))
                    {
                        result = new FileBrowserResult.Picked(replacing);
                        open = false;
                    }
                }
            }
        }
        if (!open)
            _replacing = null;
        return result;
    }

    private static IconGlyph Glyph(string paths) => IconGlyph.FromSvg(SvgDocument.Parse(
        "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" " +
        "stroke-linecap=\"round\" stroke-linejoin=\"round\">" + paths + "</svg>"));

    private static readonly IconGlyph FolderGlyph = Glyph("""<path d="M3 6a1 1 0 0 1 1-1h5l2 2h9a1 1 0 0 1 1 1v10a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1z"/>""");
    private static readonly IconGlyph FileGlyph = Glyph("""<path d="M6 3h8l4 4v14H6z"/><path d="M14 3v4h4"/>""");
    private static readonly IconGlyph Drive = Glyph("""<rect x="3" y="7" width="18" height="10" rx="2"/><path d="M7 12h.01M11 12h6"/>""");
    private static readonly IconGlyph UpGlyph = Glyph("""<path d="M12 19V5M5 12l7-7 7 7"/>""");
}
