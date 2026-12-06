using NetKitty.Logic.Sftp;
using Xunit;

namespace NetKitty.Tests.Sftp;

/// The local pane against a real temporary folder: POSIX on the Mac, real drive letters on
/// Windows.
public class LocalSourceTests : IDisposable
{
    readonly TempFolder root = new();

    public LocalSourceTests()
    {
        root.Folder("b-folder");
        root.Folder(Path.Combine("A-folder", "inner"));
        root.Write("a.txt", "x");
        var hidden = root.Write(".hidden", "y");
        root.Write("shy.txt", "z");
        // Windows' own hidden flag hides a file too; elsewhere it stays a plain file.
        if (OperatingSystem.IsWindows()) File.SetAttributes(root.Combine("shy.txt"), FileAttributes.Hidden);
        _ = hidden;
    }

    public void Dispose() => root.Dispose();

    LocalFileSource Source() => new(root.Path);

    async Task<FilePaneModel> Pane(string? folder = null)
    {
        var pane = new FilePaneModel(new LocalFileSource(folder ?? root.Path));
        await pane.StartAsync();
        return pane;
    }

    static string[] Names(FilePaneModel pane) => pane.Rows.Where(row => !row.IsParent).Select(row => row.Name).ToArray();

    [Fact]
    public async Task NothingIsReadUntilThePaneStarts()
    {
        var pane = new FilePaneModel(Source());
        Assert.Empty(pane.Entries);
        Assert.False(pane.HasStarted);
        await pane.StartAsync();
        Assert.NotEmpty(pane.Entries);
    }

    [Fact]
    public async Task ListsFoldersFirstAndHidesHiddenFiles()
    {
        var pane = await Pane();
        var shy = OperatingSystem.IsWindows() ? Array.Empty<string>() : ["shy.txt"];
        Assert.Equal(["A-folder", "b-folder", "a.txt", .. shy], Names(pane));
        pane.ShowsHidden = true;
        Assert.Equal(["A-folder", "b-folder", ".hidden", "a.txt", "shy.txt"], Names(pane));
        Assert.True(pane.Rows.Single(row => row.Name == ".hidden").IsDimmed);
        var file = pane.Entries.Single(entry => entry.Name == "a.txt");
        Assert.Equal(1, file.Size);
        Assert.NotNull(file.Modified);
        Assert.Equal("txt", file.KindText);
        Assert.Equal(OperatingSystem.IsWindows(), file.Permissions is null);
    }

    [Fact]
    public async Task NavigatesWithBackForwardAndUp()
    {
        var pane = await Pane();
        var home = pane.Path;
        Assert.False(pane.CanGoBack);
        Assert.True(pane.Rows[0].IsParent, "a `..` row leads up");
        Assert.True(await pane.OpenAsync(pane.Rows.First(row => row.Name == "A-folder")));
        Assert.Equal("A-folder", FilePaths.Name(pane.Path, pane.Style));
        Assert.Equal(["inner"], Names(pane));
        await pane.GoUpAsync();
        Assert.Equal(home, pane.Path);
        await pane.GoBackAsync();
        Assert.Equal("A-folder", FilePaths.Name(pane.Path, pane.Style));
        await pane.GoForwardAsync();
        Assert.Equal(home, pane.Path);
        Assert.False(pane.CanGoForward);
        Assert.False(await pane.OpenAsync(pane.Entries.Single(entry => entry.Name == "a.txt")), "a file is not a folder");
        Assert.Equal(home, pane.Path);
        Assert.Equal(FilePaths.Name(home, pane.Style), pane.VisibleCrumbs[^1].Name);
    }

    [Fact]
    public async Task AFolderThatIsGoneSaysSoAndStaysPut()
    {
        var pane = await Pane();
        var home = pane.Path;
        await pane.NavigateAsync(root.Combine("missing"));
        Assert.NotNull(pane.ErrorMessage);
        Assert.Equal(home, pane.Path);
    }

    [Fact]
    public async Task AFilterIsForTheFolderItWasTypedIn()
    {
        var pane = await Pane();
        pane.Filter = "A.T";
        Assert.Equal(["a.txt"], Names(pane));
        Assert.False(pane.ShowsNoMatches);
        pane.Filter = "hidden";
        Assert.True(pane.ShowsNoMatches);
        Assert.Contains("One hidden file", pane.NoMatchesMessage);
        await pane.NavigateAsync(root.Combine("b-folder"));
        Assert.Equal("", pane.Filter);
    }

    [Fact]
    public async Task SortsByTheColumnClicked()
    {
        var pane = await Pane();
        pane.Sort = pane.Sort.Toggled(FileColumn.Name);
        Assert.Equal("b-folder", Names(pane)[0]);
        Assert.True(pane.Rows[0].IsParent, "`..` stays on top whatever the sort");
    }

    [Fact]
    public async Task NewFolderRenameAndDelete()
    {
        var pane = await Pane();
        await pane.CreateFolderAsync("../escape");
        Assert.NotNull(pane.ErrorMessage);
        Assert.False(Directory.Exists(Path.Combine(Path.GetDirectoryName(root.Path)!, "escape")));
        pane.ErrorMessage = null;
        await pane.CreateFolderAsync("  new  ");
        Assert.Null(pane.ErrorMessage);
        Assert.Contains(pane.Entries, entry => entry.Name == "new" && entry.IsDirectory);

        var file = pane.Entries.Single(entry => entry.Name == "a.txt");
        await pane.RenameAsync(file, "../out.txt");
        Assert.NotNull(pane.ErrorMessage);
        pane.ErrorMessage = null;
        await pane.RenameAsync(file, "b-folder");
        Assert.NotNull(pane.ErrorMessage); // an existing name is not replaced
        pane.ErrorMessage = null;
        await pane.RenameAsync(file, "c.txt");
        Assert.Null(pane.ErrorMessage);
        Assert.Contains(pane.Entries, entry => entry.Name == "c.txt");

        var doomed = pane.Entries.Where(entry => entry.Name is "c.txt" or "new").ToList();
        Assert.Equal("Delete 2 items?", pane.DeleteQuestion(doomed).Replace("Move 2 items to the Recycle Bin?", "Delete 2 items?"));
        var recycled = new List<string>();
        var recycling = new FilePaneModel(new LocalFileSource(root.Path) { Recycle = (path, _) => recycled.Add(path) });
        await recycling.StartAsync();
        await recycling.DeleteAsync(recycling.Entries.Where(entry => entry.Name == "c.txt").ToList());
        Assert.Single(recycled);
        Assert.True(File.Exists(root.Combine("c.txt")), "the bin took it, not a delete");
        await pane.DeleteAsync(doomed);
        Assert.DoesNotContain(pane.Entries, entry => entry.Name is "c.txt" or "new");
    }

    [Fact]
    public async Task ACopyLeavesNoPartialFileAndCanBeCancelled()
    {
        var big = root.Write("big.bin", new string('x', 3 << 20));
        var target = root.Combine("b-folder", "big.bin");
        var seen = new List<ulong>();
        var copied = await LocalFileSource.CopyFileAsync(big, target, (done, _) => seen.Add(done), CancellationToken.None);
        Assert.Equal((ulong)(3 << 20), copied);
        Assert.Equal(3 << 20, new FileInfo(target).Length);
        Assert.True(seen.Count >= 3);

        using var cancel = new CancellationTokenSource();
        var other = root.Combine("b-folder", "other.bin");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LocalFileSource.CopyFileAsync(big, other,
            (done, _) => { if (done > 0) cancel.Cancel(); }, cancel.Token));
        Assert.Equal(["big.bin"], Directory.EnumerateFileSystemEntries(root.Combine("b-folder")).Select(Path.GetFileName));
    }

    [Fact]
    public async Task ThisPCListsTheDrives()
    {
        var drives = new List<FileEntry>
        {
            new() { Name = "Windows (C:)", Path = @"C:\", Kind = FileEntryKind.Drive, DriveKind = "Local Disk", Size = 1 << 30 },
            new() { Name = "Network Drive (Z:)", Path = @"Z:\", Kind = FileEntryKind.Drive, DriveKind = "Network Drive" },
        };
        var source = new LocalFileSource(root.Path, PathStyle.Windows, () => drives);
        var listed = await source.ListAsync(FilePaths.ComputerPath);
        Assert.Equal(["Windows (C:)", "Network Drive (Z:)"], listed.Select(entry => entry.Name));
        Assert.True(listed[0].IsDirectory);
        Assert.Equal("Local Disk", listed[0].KindText);
        Assert.Equal("1 GB", listed[0].SizeText);
    }

    [Fact]
    public async Task OnWindowsTheTopIsThisPCWithRealDrives()
    {
        if (!OperatingSystem.IsWindows()) return;
        var pane = new FilePaneModel(new LocalFileSource(root.Path));
        await pane.StartAsync();
        Assert.Equal("This PC", pane.VisibleCrumbs[0].Name);
        Assert.Equal(FilePaths.Root(root.Path, PathStyle.Windows)!.TrimEnd('\\'), pane.VisibleCrumbs[1].Name);
        await pane.NavigateAsync(pane.VisibleCrumbs[0].Path);
        Assert.Equal("", pane.Path);
        Assert.False(pane.CanGoUp);
        var system = Path.GetPathRoot(Environment.SystemDirectory)!;
        var drive = Assert.Single(pane.Rows, row => FilePaths.StringsEqual(row.Path, system, PathStyle.Windows));
        Assert.Equal(FileEntryKind.Drive, drive.Kind);
        Assert.True(await pane.OpenAsync(drive));
        Assert.Equal(system, pane.Path);
        Assert.True(pane.Rows[0].IsParent);
        await pane.GoUpAsync();
        Assert.Equal("", pane.Path);
    }

    [Fact]
    public void ANameFromAServerStaysInTheFolder()
    {
        Assert.Equal(root.Combine("ok.txt"), LocalFileSource.LocalDestination("ok.txt", root.Path));
        Assert.Null(LocalFileSource.LocalDestination("../up.txt", root.Path));
        Assert.Null(LocalFileSource.LocalDestination("x:y", root.Path));
        // A link already sitting there could carry the write elsewhere.
        if (TempFolder.TryLink(root.Combine("link"), Path.GetTempPath(), directory: false))
            Assert.Null(LocalFileSource.LocalDestination("link", root.Path));
        if (TempFolder.TryLink(root.Combine("dangling"), root.Combine("nowhere"), directory: false))
            Assert.Null(LocalFileSource.LocalDestination("dangling", root.Path));
    }
}
