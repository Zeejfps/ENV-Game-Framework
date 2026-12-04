namespace ZGF.Gui.Immediate.Widgets;

/// <summary>What a place a <see cref="FileBrowser"/> lists is: one of the user's own folders, or a drive or card mounted.</summary>
public enum FilePlaceKind
{
    Pictures,
    Downloads,
    Documents,
    Desktop,
    Home,

    /// <summary>A drive or card mounted, as a Steam Deck's microSD card or a USB stick, named by its volume.</summary>
    Drive,
}

/// <summary>A folder a <see cref="FileBrowser"/> offers to start in: <see cref="Path"/>, of <see cref="Kind"/>, and the name
/// of a <see cref="FilePlaceKind.Drive"/>'s volume, which the app has no word for.</summary>
public sealed record FilePlace(FilePlaceKind Kind, string Path, string VolumeName = "");

/// <summary>The operating system whose places are read.</summary>
public enum FileSystemKind
{
    Windows,
    MacOs,
    Linux,
}

/// <summary>
/// What a machine says about where the user's folders are, read by <see cref="FilePlaces.Of"/>: its system, the user's home
/// and name, and ways to read a text file, to tell whether a folder is there and to list a folder's folders, each of which
/// may fail by answering nothing. <see cref="Known"/> holds the folders the system names itself (Windows' known folders), and
/// <see cref="Drives"/> the drives it has ready, each its root and the name it is shown by (Windows' drive letters).
/// </summary>
public sealed record FilePlaceFacts(
    FileSystemKind System,
    string Home,
    string UserName,
    Func<string, string?> ReadText,
    Func<string, bool> FolderExists,
    Func<string, IReadOnlyList<string>> FoldersIn,
    IReadOnlyDictionary<FilePlaceKind, string> Known,
    Func<IReadOnlyList<(string Root, string Name)>> Drives);

/// <summary>
/// The places a file browser starts from on this machine, Pictures first, as a picture is what is picked most: Pictures,
/// Downloads, Documents, the desktop and home, each only where its folder is there, and the drives and cards mounted. On
/// Windows the user's known folders, Downloads under home; on macOS the folders under home and the volumes in
/// <c>/Volumes</c>; on Linux the XDG user directories (<c>~/.config/user-dirs.dirs</c>, which a desktop in another language
/// names in it), else the English names under home, and what is mounted under <c>/run/media</c> (a Steam Deck's microSD card,
/// by its label or as <c>mmcblk0p1</c>) and <c>/media</c>.
/// </summary>
public static class FilePlaces
{
    /// <summary>The places on this machine.</summary>
    public static IReadOnlyList<FilePlace> OfThisMachine()
    {
        var system = OperatingSystem.IsWindows() ? FileSystemKind.Windows : OperatingSystem.IsMacOS() ? FileSystemKind.MacOs : FileSystemKind.Linux;
        var known = new Dictionary<FilePlaceKind, string>();
        if (system == FileSystemKind.Windows)
        {
            Know(known, FilePlaceKind.Pictures, Environment.SpecialFolder.MyPictures);
            Know(known, FilePlaceKind.Documents, Environment.SpecialFolder.MyDocuments);
            Know(known, FilePlaceKind.Desktop, Environment.SpecialFolder.DesktopDirectory);
        }
        var facts = new FilePlaceFacts(system, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName,
            ReadText, Directory.Exists, FoldersIn, known, ReadyDrives);
        return Of(facts);
    }

    /// <summary>The drives ready on this machine, each by its label and letter, "Data (D:)", or its letter alone; one that cannot
    /// be read, as a card reader with no card, is left out alone.</summary>
    private static IReadOnlyList<(string Root, string Name)> ReadyDrives()
    {
        DriveInfo[] drives;
        try
        {
            drives = DriveInfo.GetDrives();
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
        var ready = new List<(string Root, string Name)>();
        foreach (var drive in drives)
        {
            try
            {
                if (!drive.IsReady)
                    continue;
                var letter = drive.Name.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var label = drive.VolumeLabel;
                ready.Add((drive.RootDirectory.FullName, label.Length > 0 ? $"{label} ({letter})" : letter));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
        return ready;
    }

    private static void Know(Dictionary<FilePlaceKind, string> known, FilePlaceKind kind, Environment.SpecialFolder folder)
    {
        var path = Environment.GetFolderPath(folder);
        if (path.Length > 0)
            known[kind] = path;
    }

    private static string? ReadText(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static IReadOnlyList<string> FoldersIn(string path)
    {
        try
        {
            return Directory.Exists(path) ? Directory.GetDirectories(path) : [];
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The places <paramref name="facts"/> tell of, those whose folders are there, in the order they are offered.</summary>
    public static IReadOnlyList<FilePlace> Of(FilePlaceFacts facts)
    {
        var places = new List<FilePlace>();
        var userDirs = facts.System == FileSystemKind.Linux
            ? UserDirs(facts.ReadText(Path.Combine(facts.Home, ".config", "user-dirs.dirs")), facts.Home)
            : new Dictionary<FilePlaceKind, string>();
        foreach (var (kind, english) in (ReadOnlySpan<(FilePlaceKind, string)>)
                 [(FilePlaceKind.Pictures, "Pictures"), (FilePlaceKind.Downloads, "Downloads"), (FilePlaceKind.Documents, "Documents"),
                     (FilePlaceKind.Desktop, "Desktop")])
        {
            var path = facts.Known.TryGetValue(kind, out var known) ? known
                : userDirs.TryGetValue(kind, out var named) ? named
                : Path.Combine(facts.Home, english);
            // A user directory set to home itself is how XDG turns one off.
            if (path != facts.Home && facts.FolderExists(path) && places.All(place => place.Path != path))
                places.Add(new FilePlace(kind, path));
        }
        if (facts.FolderExists(facts.Home))
            places.Add(new FilePlace(FilePlaceKind.Home, facts.Home));
        foreach (var drive in Drives(facts))
            places.Add(drive);
        return places;
    }

    private static readonly string[] MountRoots = ["/run/media", "/media"];

    /// <summary>The drives and cards mounted, by their volumes' names.</summary>
    private static IEnumerable<FilePlace> Drives(FilePlaceFacts facts)
    {
        switch (facts.System)
        {
            case FileSystemKind.Windows:
                // Every drive, as a picture may be on any and Up stops at a drive's root.
                foreach (var (root, name) in facts.Drives())
                    yield return new FilePlace(FilePlaceKind.Drive, root, name);
                yield break;
            case FileSystemKind.MacOs:
                foreach (var volume in facts.FoldersIn("/Volumes"))
                {
                    // The startup disk is there too, as a link to the root.
                    if (volume != "/Volumes/Macintosh HD")
                        yield return new FilePlace(FilePlaceKind.Drive, volume, Path.GetFileName(volume));
                }
                yield break;
            case FileSystemKind.Linux:
                var seen = new HashSet<string>();
                foreach (var root in MountRoots)
                {
                    foreach (var mount in facts.FoldersIn(root))
                    {
                        // A user's own folder of mounts holds their volumes; anything else there is a volume itself.
                        if (Path.GetFileName(mount) == facts.UserName)
                        {
                            foreach (var volume in facts.FoldersIn(mount))
                            {
                                if (seen.Add(volume))
                                    yield return new FilePlace(FilePlaceKind.Drive, volume, Path.GetFileName(volume));
                            }
                        }
                        else if (seen.Add(mount))
                            yield return new FilePlace(FilePlaceKind.Drive, mount, Path.GetFileName(mount));
                    }
                }
                yield break;
            default:
                throw new ArgumentOutOfRangeException(nameof(facts), facts.System, null);
        }
    }

    /// <summary>The user directories <paramref name="text"/>, the contents of <c>user-dirs.dirs</c>, names: lines such as
    /// <c>XDG_PICTURES_DIR="$HOME/Bilder"</c>, each a path under home or absolute; anything else is passed over.</summary>
    public static IReadOnlyDictionary<FilePlaceKind, string> UserDirs(string? text, string home)
    {
        var dirs = new Dictionary<FilePlaceKind, string>();
        if (text == null)
            return dirs;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('#'))
                continue;
            var equals = line.IndexOf('=');
            if (equals < 0)
                continue;
            FilePlaceKind? kind = line[..equals] switch
            {
                "XDG_PICTURES_DIR" => FilePlaceKind.Pictures,
                "XDG_DOWNLOAD_DIR" => FilePlaceKind.Downloads,
                "XDG_DOCUMENTS_DIR" => FilePlaceKind.Documents,
                "XDG_DESKTOP_DIR" => FilePlaceKind.Desktop,
                _ => null,
            };
            if (kind == null)
                continue;
            var value = line[(equals + 1)..].Trim();
            if (value.Length < 2 || value[0] != '"' || value[^1] != '"')
                continue;
            value = value[1..^1];
            string path;
            if (value == "$HOME")
                path = home;
            else if (value.StartsWith("$HOME/", StringComparison.Ordinal))
                path = Path.Combine(home, value["$HOME/".Length..]);
            else if (value.StartsWith('/'))
                path = value;
            else
                continue;
            dirs[kind.Value] = path;
        }
        return dirs;
    }
}
