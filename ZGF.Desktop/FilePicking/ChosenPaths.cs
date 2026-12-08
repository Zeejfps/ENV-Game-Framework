namespace ZGF.Desktop;

/// <summary>
/// Reads the paths a command-line picker (<c>osascript</c>, <c>zenity</c>, <c>kdialog</c>,
/// <c>yad</c>) printed, one to a line, the same way for one path or several.
/// </summary>
internal static class ChosenPaths
{
    /// <summary>
    /// The absolute paths in <paramref name="output"/>, one per line, in order; empty when it has
    /// none. A line that does not start with <c>/</c> continues the path before it, as a file name
    /// may hold a newline but no path starts any other way; empty lines, as the newline the tools
    /// end with leaves, are dropped. A trailing <c>/</c>, as macOS ends a folder with, is cut
    /// (but <c>/</c> itself is kept).
    /// </summary>
    public static IReadOnlyList<string> FromLines(string output)
    {
        var paths = new List<string>();
        foreach (var line in output.Split('\n'))
        {
            if (line.Length == 0) continue;
            if (line[0] != '/' && paths.Count > 0)
                paths[^1] += "\n" + line;
            else
                paths.Add(line);
        }

        for (var i = 0; i < paths.Count; i++)
        {
            if (paths[i].Length > 1 && paths[i].EndsWith('/'))
                paths[i] = paths[i].TrimEnd('/');
        }
        return paths;
    }
}
