using System.Text;

namespace ZGF.AppUtils;

public sealed class LinuxDesktopEntry
{
    private readonly string _name;
    private readonly string _comment;
    private readonly string _startupWmClass;
    private readonly string _categories;
    private readonly string _iconSource;

    public string DesktopFileName { get; }
    public string IconFileName { get; }
    public string ManagedMarker { get; }

    public LinuxDesktopEntry(
        string fileStem,
        string name,
        string comment,
        string startupWmClass,
        string categories,
        string iconSource)
    {
        if (string.IsNullOrEmpty(fileStem)
            || fileStem.Any(char.IsWhiteSpace)
            || fileStem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || fileStem.IndexOfAny(['/', '\\']) >= 0)
            throw new ArgumentException($"Not a usable file stem: '{fileStem}'", nameof(fileStem));

        _name = SingleLine(name, nameof(name));
        _comment = SingleLine(comment, nameof(comment));
        _startupWmClass = SingleLine(startupWmClass, nameof(startupWmClass));
        _categories = SingleLine(categories, nameof(categories));
        _iconSource = iconSource;

        DesktopFileName = fileStem + ".desktop";
        IconFileName = fileStem + ".png";
        ManagedMarker = $"X-{fileStem}-Managed=true";
    }

    public void EnsureRegistered()
    {
        if (!OperatingSystem.IsLinux()) return;

        var appImage = OwnAppImage(
            Environment.GetEnvironmentVariable("APPIMAGE"),
            Environment.GetEnvironmentVariable("APPDIR"),
            Environment.ProcessPath);
        if (appImage == null) return;

        try
        {
            Ensure(appImage, DataHome());
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Could not update the application menu entry: {e.Message}");
        }
    }

    // The AppImage this process was started from, or null when it was not started from one. APPIMAGE alone does not
    // say: every process an AppImage starts inherits it, so an app run from a terminal that another AppImage opened
    // would take that one for its own and point its entry at it. The process is the AppImage's only when its
    // executable is inside APPDIR, the AppImage's own mount, which the AppImage's runtime sets with APPIMAGE.
    public static string? OwnAppImage(string? appImage, string? appDir, string? processPath)
    {
        if (string.IsNullOrEmpty(appImage) || !Path.IsPathRooted(appImage)) return null;
        if (string.IsNullOrEmpty(appDir) || !Path.IsPathRooted(appDir)) return null;
        if (string.IsNullOrEmpty(processPath) || !Path.IsPathRooted(processPath)) return null;

        var mount = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appDir)) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(processPath).StartsWith(mount, StringComparison.Ordinal)) return null;
        return appImage;
    }

    public bool Ensure(string appImagePath, string dataHome)
    {
        var iconDirectory = Path.Combine(dataHome, "icons");
        var iconPath = Path.Combine(iconDirectory, IconFileName);
        if (!File.Exists(iconPath) && File.Exists(_iconSource))
        {
            Directory.CreateDirectory(iconDirectory);
            File.Copy(_iconSource, iconPath, overwrite: true);
        }

        var applicationsDirectory = Path.Combine(dataHome, "applications");
        var desktopPath = Path.Combine(applicationsDirectory, DesktopFileName);
        var contents = Build(appImagePath, iconPath);
        if (File.Exists(desktopPath))
        {
            var existing = File.ReadAllText(desktopPath);
            if (existing == contents) return false;
            if (!existing.Split('\n').Any(line => line.Trim() == ManagedMarker)) return false;
        }

        Directory.CreateDirectory(applicationsDirectory);
        var part = desktopPath + ".part";
        File.WriteAllText(part, contents);
        File.Move(part, desktopPath, overwrite: true);
        return true;
    }

    public string Build(string appImagePath, string iconPath) => string.Join('\n',
    [
        "[Desktop Entry]",
        "Type=Application",
        "Name=" + _name,
        "Comment=" + _comment,
        "Exec=" + ExecValue(appImagePath),
        "TryExec=" + StringValue(appImagePath),
        "Icon=" + StringValue(iconPath),
        "StartupWMClass=" + _startupWmClass,
        "Categories=" + _categories,
        "Terminal=false",
        ManagedMarker,
        "",
    ]);

    private static string SingleLine(string value, string parameterName)
    {
        if (string.IsNullOrEmpty(value) || value.IndexOfAny(['\n', '\r']) >= 0)
            throw new ArgumentException($"Must be a non-empty single line: '{value}'", parameterName);
        return value;
    }

    // Desktop Entry spec, "Possible value types": string values escape backslashes; Exec also
    // quotes the path, backslash-escapes \ " ` $ inside the quotes, and doubles a literal %.
    private static string StringValue(string value) => value.Replace(@"\", @"\\");

    private static string ExecValue(string path)
    {
        var quoted = new StringBuilder(path.Length + 8);
        foreach (var c in path)
        {
            if (c is '\\' or '"' or '`' or '$') quoted.Append('\\');
            if (c == '%') quoted.Append('%');
            quoted.Append(c);
        }
        return StringValue("\"" + quoted + "\"");
    }

    private static string DataHome()
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (!string.IsNullOrEmpty(xdg) && Path.IsPathRooted(xdg)) return xdg;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
    }
}
