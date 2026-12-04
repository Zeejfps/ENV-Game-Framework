using ZGF.Desktop;
using ZGF.Gui.Immediate.Widgets;

namespace ZGF.Gui.Immediate.Tests;

/// <summary>The file browser an app draws in its own window: the places it starts from, what a folder lists, the name a file is
/// saved under, and going through folders, picking and saving by the pad.</summary>
public sealed class FileBrowserTests : IDisposable
{
    private static readonly FileBrowserWords Words = new("Pictures", "Downloads", "Documents", "Desktop", "Home", "Up", "Back", "Cancel",
        "Save", "File name", "Nothing here", "Can't open this folder", name => "Replace " + name + "?", "It is there already.", "Replace");

    private static readonly FileBrowserLook Look = new(RowHeight: 48f, FontSize: 18f, DetailSize: 14f, Gap: 16f, PlacesWidth: 240f, Inset: 32f);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "zgf-files-" + Guid.NewGuid().ToString("N"));
    private FileBrowser _browser = null!;
    private FileBrowserResult? _result;
    private UiFrames _frames = null!;

    public FileBrowserTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Holidays"));
        File.WriteAllBytes(Path.Combine(_root, "b.png"), [1]);
        File.WriteAllBytes(Path.Combine(_root, "a.JPG"), [1, 2]);
        File.WriteAllBytes(Path.Combine(_root, "notes.txt"), [1]);
        File.WriteAllBytes(Path.Combine(_root, ".hidden.png"), [1]);
        File.WriteAllBytes(Path.Combine(_root, "Holidays", "beach.png"), [1]);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Show(FileBrowserRequest request, IReadOnlyList<FilePlace>? places = null,
        Func<string, IReadOnlyList<string>, FileListing>? read = null, FileBrowserLook? look = null)
    {
        _browser = new FileBrowser(request, places ?? [new FilePlace(FilePlaceKind.Pictures, _root)], read: read);
        _frames = new UiFrames(new DefaultUiState(), width: 1280f, height: 800f, body: ui =>
        {
            ui.UsualHintLabels = new UsualHintLabels("Select", "Back", "Options", "Type");
            if (_result != null)
                return;
            _result = _browser.Render(ui, look ?? Look, Words);
        }) { FrameTime = 1f / 60f };
        Read();
    }

    /// <summary>Frames until the folder open is read, which happens off the UI thread.</summary>
    private void Read()
    {
        for (var i = 0; i < 500 && _browser.Listing == null; i++)
        {
            Thread.Sleep(5);
            _frames.Frame();
        }
        Assert.NotNull(_browser.Listing);
        _frames.Frame(3);
    }

    private static FileBrowserRequest.Open Pictures => new("Choose a picture", [".png", ".jpg"]);

    [Fact]
    public void A_folder_lists_its_folders_then_its_files_of_the_kinds_asked_for_by_name_hidden_ones_left_out()
    {
        var listed = Assert.IsType<FileListing.Listed>(FileListing.Of(_root, [".png", ".jpg"]));

        Assert.Equal(["Holidays", "a.JPG", "b.png"], listed.Entries.Select(entry => entry.Name));
        Assert.True(listed.Entries[0].IsFolder);
    }

    [Fact]
    public void A_folder_that_is_not_there_is_unreadable()
    {
        Assert.IsType<FileListing.Unreadable>(FileListing.Of(Path.Combine(_root, "gone"), []));
    }

    [Fact]
    public void A_file_saved_takes_the_kind_asked_for_unless_it_has_it_and_a_name_no_file_can_have_is_none()
    {
        Assert.Equal(Path.Combine(_root, "clip.mp4"), FileBrowser.SavePath(_root, " clip ", [".mp4"]));
        Assert.Equal(Path.Combine(_root, "clip.MP4"), FileBrowser.SavePath(_root, "clip.MP4", [".mp4"]));
        Assert.Null(FileBrowser.SavePath(_root, "  ", [".mp4"]));
        Assert.Null(FileBrowser.SavePath(_root, "..", [".mp4"]));
        Assert.Null(FileBrowser.SavePath(_root, "a/b", [".mp4"]));
    }

    [Fact]
    public void Linux_places_follow_the_user_directories_and_list_a_cards_volume()
    {
        var folders = new HashSet<string> { "/home/deck", Path.Combine("/home/deck", "Bilder"), Path.Combine("/home/deck", "Downloads"), "/run/media/deck/SD" };
        var facts = new FilePlaceFacts(FileSystemKind.Linux, "/home/deck", "deck",
            path => path == Path.Combine("/home/deck", ".config", "user-dirs.dirs")
                ? "# written by xdg-user-dirs-update\nXDG_PICTURES_DIR=\"$HOME/Bilder\"\nXDG_DESKTOP_DIR=\"$HOME\"\n"
                : null,
            folders.Contains,
            path => path switch
            {
                "/run/media" => ["/run/media/deck"],
                "/run/media/deck" => ["/run/media/deck/SD"],
                _ => [],
            },
            new Dictionary<FilePlaceKind, string>(), () => []);

        var places = FilePlaces.Of(facts);

        Assert.Equal(
            [
                new FilePlace(FilePlaceKind.Pictures, Path.Combine("/home/deck", "Bilder")),
                new FilePlace(FilePlaceKind.Downloads, Path.Combine("/home/deck", "Downloads")),
                new FilePlace(FilePlaceKind.Home, "/home/deck"),
                new FilePlace(FilePlaceKind.Drive, "/run/media/deck/SD", "SD"),
            ],
            places);
    }

    [Fact]
    public void Windows_places_are_its_known_folders_and_Downloads_under_home()
    {
        var home = Path.Combine("C:", "Users", "me");
        var pictures = Path.Combine("D:", "Pics");
        var downloads = Path.Combine(home, "Downloads");
        var facts = new FilePlaceFacts(FileSystemKind.Windows, home, "me", _ => null,
            path => path == home || path == pictures || path == downloads, _ => [],
            new Dictionary<FilePlaceKind, string> { [FilePlaceKind.Pictures] = pictures }, () => [(@"C:\", "C:"), (@"D:\", "Data (D:)")]);

        Assert.Equal([pictures, downloads, home, @"C:\", @"D:\"], FilePlaces.Of(facts).Select(place => place.Path));
        Assert.Equal(new FilePlace(FilePlaceKind.Drive, @"D:\", "Data (D:)"), FilePlaces.Of(facts)[^1]);
    }

    [Fact]
    public void A_second_drive_is_a_place_pressing_it_opens_its_root()
    {
        var second = Path.Combine(_root, "Holidays");
        Show(Pictures, [new FilePlace(FilePlaceKind.Pictures, _root), new FilePlace(FilePlaceKind.Drive, second, "Data (D:)")]);

        _frames.ClickOn(Selector.OfRole(SemanticRole.Button, "Data (D:)")).Frame(2);
        Read();

        Assert.Equal(second, _browser.Folder);
        Assert.True(_frames.Drew("beach.png"));
    }

    [Fact]
    public void Every_entry_of_a_folder_past_five_thousand_is_listed()
    {
        var big = Path.Combine(_root, "Big");
        Directory.CreateDirectory(big);
        for (var i = 0; i < 5001; i++)
            File.WriteAllBytes(Path.Combine(big, $"shot {i}.png"), []);

        var listed = Assert.IsType<FileListing.Listed>(FileListing.Of(big, [".png"]));

        Assert.Equal(5001, listed.Entries.Count);
        Assert.Equal("shot 5000.png", listed.Entries[^1].Name);
    }

    [Fact]
    public void A_folder_is_read_off_the_UI_thread_frames_going_on_meanwhile()
    {
        var many = Path.Combine(_root, "Many");
        Directory.CreateDirectory(many);
        for (var i = 0; i < 3000; i++)
            File.WriteAllBytes(Path.Combine(many, $"log {i}.txt"), []);
        File.WriteAllBytes(Path.Combine(many, "the one.png"), []);
        using var gate = new ManualResetEventSlim();
        var readOn = 0;
        _browser = new FileBrowser(Pictures, [new FilePlace(FilePlaceKind.Pictures, many)], read: (folder, kinds) =>
        {
            readOn = Environment.CurrentManagedThreadId;
            gate.Wait();
            return FileListing.Of(folder, kinds);
        });
        _frames = new UiFrames(new DefaultUiState(), width: 1280f, height: 800f, body: ui => _result ??= _browser.Render(ui, Look, Words))
            { FrameTime = 1f / 60f };

        _frames.Frame(3);
        Assert.Null(_browser.Listing);
        Assert.NotEqual(Environment.CurrentManagedThreadId, readOn);

        gate.Set();
        Read();
        var listed = Assert.IsType<FileListing.Listed>(_browser.Listing);
        Assert.Equal(["the one.png"], listed.Entries.Select(entry => entry.Name));
        Assert.True(_frames.Drew("the one.png"));
    }

    [Fact]
    public void The_list_takes_focus_A_opens_a_folder_and_B_goes_back_then_cancels()
    {
        Show(Pictures);
        Assert.True(_frames.Frame(ui => ui.HasFocus(EntryId(ui, "Holidays"))));

        _frames.TapGamepad(GamepadButton.A).Frame(3);
        Assert.Equal(Path.Combine(_root, "Holidays"), _browser.Folder);

        _frames.TapGamepad(GamepadButton.B).Frame(2);
        Assert.Equal(_root, _browser.Folder);
        Assert.Null(_result);

        _frames.TapGamepad(GamepadButton.B).Frame(2);
        Assert.IsType<FileBrowserResult.Cancelled>(_result);
    }

    [Fact]
    public void A_on_a_file_picks_it()
    {
        Show(Pictures);

        _frames.TapGamepad(GamepadButton.DpadDown).Frame(2).TapGamepad(GamepadButton.A).Frame(2);

        Assert.Equal(new FileBrowserResult.Picked(Path.Combine(_root, "a.JPG")), _result);
    }

    [Fact]
    public void A_folder_is_in_the_place_holding_it_most_closely()
    {
        var holidays = Path.Combine(_root, "Holidays");
        var browser = new FileBrowser(Pictures, [new FilePlace(FilePlaceKind.Home, _root), new FilePlace(FilePlaceKind.Pictures, holidays)]);

        Assert.Equal(FilePlaceKind.Pictures, browser.PlaceOf(Path.Combine(holidays, "June"))?.Kind);
        Assert.Equal(FilePlaceKind.Home, browser.PlaceOf(_root)?.Kind);
        Assert.Null(browser.PlaceOf(Path.GetTempPath()));
    }

    [Fact]
    public void Up_opens_the_folder_holding_the_one_open()
    {
        Show(Pictures);
        _browser.Open(Path.Combine(_root, "Holidays"));

        _browser.Up();

        Assert.Equal(_root, _browser.Folder);
    }

    [Fact]
    public void Saving_over_a_file_is_asked_first_and_Replace_picks_it()
    {
        Show(new FileBrowserRequest.Save("Save", "b", [".png"]));

        _frames.ClickOn(Selector.OfRole(SemanticRole.Button, "Save")).Frame(40);
        Assert.Null(_result);
        Assert.True(_frames.Drew("Replace b.png?"));

        _frames.ClickOn(Selector.OfRole(SemanticRole.Button, "Replace")).Frame(2);

        Assert.Equal(new FileBrowserResult.Picked(Path.Combine(_root, "b.png")), _result);
    }

    [Fact]
    public void A_new_name_saves_at_once_and_a_file_pressed_puts_its_name_in_the_field()
    {
        Show(new FileBrowserRequest.Save("Save", "fresh", [".png"]));
        _frames.ClickOn(Selector.OfRole(SemanticRole.Button, "b.png")).Frame(2);
        Assert.Equal("b.png", _browser.Name);
        _browser.Rename("fresh");

        _frames.ClickOn(Selector.OfRole(SemanticRole.Button, "Save")).Frame(2);

        Assert.Equal(new FileBrowserResult.Picked(Path.Combine(_root, "fresh.png")), _result);
    }

    [Fact]
    public void The_folder_open_is_shown_from_its_place_its_last_two_folders_after_an_ellipsis()
    {
        Show(Pictures);

        Assert.Equal("Pictures", _browser.PathShown(_root, Words));
        Assert.Equal("Pictures › Holidays", _browser.PathShown(Path.Combine(_root, "Holidays"), Words));
        Assert.Equal("Pictures › … › b › c", _browser.PathShown(Path.Combine(_root, "a", "b", "c"), Words));
        var elsewhere = Path.Combine(Path.GetTempPath(), "zgf-elsewhere");
        Assert.Equal(elsewhere, _browser.PathShown(elsewhere, Words));
    }

    [Fact]
    public void A_file_focused_is_previewed_beside_the_list_with_its_size_which_its_row_leaves_out()
    {
        Show(Pictures, look: Look with { PreviewSize = 240f });
        var a = new FileInfo(Path.Combine(_root, "a.JPG"));
        var detail = FileBrowser.Size(a.Length) + " · " + a.LastWriteTime.ToString("d", System.Globalization.CultureInfo.CurrentCulture);
        Assert.False(_frames.Drew(FileBrowser.Size(a.Length)));
        Assert.False(_frames.Drew(detail));

        _frames.TapGamepad(GamepadButton.DpadDown).Frame(2);

        Assert.True(_frames.Drew(detail));
        // Beside the list, at the panel's right.
        Assert.True(_frames.TextRects().First(text => text.Text == detail).Rect.X > 1280f - 240f - 80f);
    }

    [Fact]
    public void The_list_keeps_a_ring_standing_outside_its_rows_inside_its_clip()
    {
        _browser = new FileBrowser(Pictures, [new FilePlace(FilePlaceKind.Pictures, _root)]);
        var state = new DefaultUiState { Theme = UiTheme.Dark with { FocusRingGap = 3f, FocusRingWidth = 4f } };
        _frames = new UiFrames(state, width: 1280f, height: 800f, body: ui => _result ??= _browser.Render(ui, Look, Words)) { FrameTime = 1f / 60f };
        Read();

        var row = _frames.RectOf(ui => EntryId(ui, "Holidays"));
        var list = _frames.RectOf(ui =>
        {
            using (ui.UniqueId(ui.GetId("file-browser")))
                return ui.GetId("list");
        });
        Assert.True(row.X - list.X >= 7f - 0.01f);
        Assert.True(row.Y - list.Y >= 7f - 0.01f);
        Assert.True(list.Right - row.Right >= 7f - 0.01f);
    }

    private static int EntryId(Ui ui, string name)
    {
        using (ui.UniqueId(ui.GetId("file-browser")))
        using (ui.Id(name))
            return ui.GetId("entry");
    }
}
