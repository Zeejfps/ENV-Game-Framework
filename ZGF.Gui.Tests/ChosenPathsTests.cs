using ZGF.Desktop;

namespace ZGF.Gui.Tests;

/// <summary>
/// The macOS chooser and the Linux command-line pickers print their paths one to a line, and
/// <c>ChosenPaths</c> reads one path and several alike.
/// </summary>
public sealed class ChosenPathsTests
{
    [Fact]
    public void OnePathEndedByANewlineIsThatPath()
    {
        Assert.Equal(["/home/ann/notes.txt"], ChosenPaths.FromLines("/home/ann/notes.txt\n"));
    }

    [Fact]
    public void SeveralPathsAreReadInOrder()
    {
        Assert.Equal(
            ["/home/ann/a.png", "/home/ann/b c.png", "/srv/d.png"],
            ChosenPaths.FromLines("/home/ann/a.png\n/home/ann/b c.png\n/srv/d.png\n"));
    }

    [Fact]
    public void NoOutputIsNoPath()
    {
        Assert.Empty(ChosenPaths.FromLines(""));
        Assert.Empty(ChosenPaths.FromLines("\n"));
    }

    [Fact]
    public void ALineNotStartingWithASlashContinuesTheNameBefore()
    {
        // A file name may hold a newline; no path starts anywhere but at "/".
        Assert.Equal(["/tmp/two\nlines.txt", "/tmp/b.txt"], ChosenPaths.FromLines("/tmp/two\nlines.txt\n/tmp/b.txt\n"));
    }

    [Fact]
    public void SpacesAroundANameAreKept()
    {
        Assert.Equal(["/tmp/ padded .txt"], ChosenPaths.FromLines("/tmp/ padded .txt\n"));
    }

    [Fact]
    public void AFoldersTrailingSlashIsCutButTheRootIsKept()
    {
        Assert.Equal(["/Users/ann/Documents", "/"], ChosenPaths.FromLines("/Users/ann/Documents/\n/\n"));
    }
}
