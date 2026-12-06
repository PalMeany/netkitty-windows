using NetKitty.Logic.Sftp;
using Xunit;

namespace NetKitty.Tests.Sftp;

public class FileListingTests
{
    static readonly FileRow[] Rows =
    [
        new("b.txt", false, DateTimeOffset.FromUnixTimeSeconds(30), 10),
        new("a.log", false, DateTimeOffset.FromUnixTimeSeconds(10), 500),
        new("src", true, DateTimeOffset.FromUnixTimeSeconds(20), null),
        new(".env", false, null, 1),
    ];

    static string[] Names(FileSort sort) => FileListing.Sorted(Rows, sort, row => row).Select(row => row.Name).ToArray();

    [Fact]
    public void FoldersStayFirstWhicheverWayItSorts()
    {
        Assert.Equal(["src", ".env", "a.log", "b.txt"], Names(new(FileColumn.Name, true)));
        Assert.Equal(["src", "b.txt", "a.log", ".env"], Names(new(FileColumn.Name, false)));
        Assert.Equal(["src", "a.log", "b.txt", ".env"], Names(new(FileColumn.Size, false)));
        Assert.Equal(["src", ".env", "a.log", "b.txt"], Names(new(FileColumn.Modified, true)));
        Assert.Equal(["src", ".env", "a.log", "b.txt"], Names(new(FileColumn.Kind, true)));
    }

    [Fact]
    public void NamesSortAsExplorerDoesNumbersAndCaseAside()
    {
        FileRow[] rows = [new("file10", false, null, 1), new("File2", false, null, 1), new("file9", false, null, 1)];
        Assert.Equal(["File2", "file9", "file10"],
            FileListing.Sorted(rows, new FileSort(), row => row).Select(row => row.Name));
    }

    [Fact]
    public void KindReadsLikeTermius()
    {
        Assert.Equal("sh", FileListing.Kind("run.SH", false));
        Assert.Equal("file", FileListing.Kind("Makefile", false));
        Assert.Equal("file", FileListing.Kind(".bashrc", false));
        Assert.Equal("yml", FileListing.Kind(".config.yml", false));
        Assert.Equal("file", FileListing.Kind("trailing.", false));
        Assert.Equal("folder", FileListing.Kind("etc", true));
        Assert.Equal("alias", FileListing.Kind("lib", false, isLink: true));
    }

    [Fact]
    public void FilterAndHiddenFiles()
    {
        Assert.Equal(3, FileListing.Visible(Rows, "", false, row => row.Name).Count);
        Assert.Equal(4, FileListing.Visible(Rows, "", true, row => row.Name).Count);
        Assert.Equal(["b.txt"], FileListing.Visible(Rows, " TXT", true, row => row.Name).Select(row => row.Name));
        // A local pane hides by Windows' flag as well as by the dot.
        Assert.Single(FileListing.Visible(Rows, "", false, row => row.Name, row => row.Name != "src"));
    }

    [Fact]
    public void KindSortsFoldersAliasesPlainFilesThenExtensions()
    {
        FileRow[] mixed =
        [
            new("z.tar.gz", false, null, 1),
            new("lib", false, null, null, IsLink: true),
            new("README", false, null, 1),
            new("a.sh", false, null, 1),
            new("etc", true, null, null),
            new("b.sh", false, null, 1),
            new("Makefile", false, null, 1),
        ];
        Assert.Equal(["etc", "lib", "Makefile", "README", "z.tar.gz", "a.sh", "b.sh"],
            FileListing.Sorted(mixed, new(FileColumn.Kind, true), row => row).Select(row => row.Name));
        // Turned round, folders stay on top, and names inside one kind still read A to Z.
        Assert.Equal(["etc", "a.sh", "b.sh", "z.tar.gz", "Makefile", "README", "lib"],
            FileListing.Sorted(mixed, new(FileColumn.Kind, false), row => row).Select(row => row.Name));
        Assert.Equal("alias", mixed[1].Kind);
        Assert.Equal("gz", mixed[0].Kind);
    }

    [Fact]
    public void TiesGoByNameEitherWay()
    {
        FileRow[] same = [new("b", false, null, 5), new("a", false, null, 5)];
        Assert.Equal(["a", "b"], FileListing.Sorted(same, new(FileColumn.Size, false), row => row).Select(row => row.Name));
        Assert.Equal(["a", "b"], FileListing.Sorted(same, new(FileColumn.Size, true), row => row).Select(row => row.Name));
    }

    [Fact]
    public void FilterSaysWhyNothingShows()
    {
        Assert.IsType<FilterResult.Showing>(FileListing.Filter(Rows, "", false, row => row.Name));
        Assert.IsType<FilterResult.Showing>(FileListing.Filter(Rows, "log", false, row => row.Name));
        Assert.Equal(new FilterResult.NoMatches(0), FileListing.Filter(Rows, "nothing", false, row => row.Name));
        Assert.Equal(new FilterResult.NoMatches(1), FileListing.Filter(Rows, "ENV", false, row => row.Name));
        Assert.IsType<FilterResult.Showing>(FileListing.Filter(Rows, "env", true, row => row.Name));
        Assert.Contains("One hidden file", FileListing.NoMatchesMessage(1));
        Assert.StartsWith("3 hidden files", FileListing.NoMatchesMessage(3));
        Assert.Equal("No files match “a b”", FileListing.NoMatchesTitle("a\nb"));
    }

    [Fact]
    public void AColumnHeaderTurnsTheSortRound()
    {
        var sort = new FileSort();
        Assert.Equal(new FileSort(FileColumn.Name, false), sort.Toggled(FileColumn.Name));
        Assert.Equal(new FileSort(FileColumn.Size, true), sort.Toggled(FileColumn.Name).Toggled(FileColumn.Size));
    }

    [Fact]
    public void ColumnsReadAsTermiusShowsThem()
    {
        Assert.Equal("--", FileText.Size(null, true));
        Assert.Equal("", FileText.Size(null, false));
        Assert.Equal("1 byte", FileText.Size(1, false));
        Assert.Equal("1023 bytes", FileText.Size(1023, false));
        Assert.Equal("1 KB", FileText.Size(1024, false));
        Assert.Equal(1.5.ToString("0.#") + " MB", FileText.Size(1024 * 1536, false));
        Assert.Equal("", FileText.Date(null));
        var entry = new FileEntry { Name = "run.sh", Path = "/srv/run.sh", Kind = FileEntryKind.File, Permissions = Convert.ToUInt32("755", 8) };
        Assert.Equal("-rwxr-xr-x", entry.ModeText);
        Assert.Equal("drwx------", new FileEntry { Name = "d", Path = "/d", Kind = FileEntryKind.Directory, Permissions = Convert.ToUInt32("700", 8) }.ModeText);
        Assert.Equal("", FileEntry.ParentRow("/").KindText);
        Assert.Equal("..", FileEntry.ParentRow("/").DisplayName);
    }
}
