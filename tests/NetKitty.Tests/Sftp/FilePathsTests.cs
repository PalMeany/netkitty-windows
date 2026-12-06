using NetKitty.Logic.Sftp;
using Xunit;

namespace NetKitty.Tests.Sftp;

/// Windows paths for this PC and POSIX paths for hosts, as text: these run the same on the
/// Mac and on Windows.
public class FilePathsTests
{
    const PathStyle Win = PathStyle.Windows;
    const PathStyle Posix = PathStyle.Posix;

    [Fact]
    public void WindowsPathsHaveOneSpelling()
    {
        Assert.Equal(@"C:\Users\nk", FilePaths.Normalize(@"c:/Users//nk\", Win));
        Assert.Equal(@"C:\", FilePaths.Normalize("C:", Win));
        Assert.Equal(@"C:\", FilePaths.Normalize(@"C:\\", Win));
        Assert.Equal(@"\\nas\share\", FilePaths.Normalize(@"\\nas\share", Win));
        Assert.Equal(@"\\nas\share\a", FilePaths.Normalize(@"//nas/share/a/", Win));
        Assert.Equal(@"C:\long", FilePaths.Normalize(@"\\?\C:\long", Win));
        Assert.Equal(@"\\nas\share\x", FilePaths.Normalize(@"\\?\UNC\nas\share\x", Win));
        Assert.Equal("", FilePaths.Normalize("", Win));
        Assert.Equal("/srv/app", FilePaths.Normalize("/srv//app/", Posix));
        Assert.Equal("/", FilePaths.Normalize("//", Posix));
    }

    [Fact]
    public void AboveADriveIsThisPC()
    {
        Assert.Equal(@"C:\Users", FilePaths.Parent(@"C:\Users\nk", Win));
        Assert.Equal(@"C:\", FilePaths.Parent(@"C:\Users", Win));
        Assert.Equal("", FilePaths.Parent(@"C:\", Win));
        Assert.Equal("", FilePaths.Parent("", Win));
        Assert.Equal(@"\\nas\share\", FilePaths.Parent(@"\\nas\share\a", Win));
        Assert.Equal("", FilePaths.Parent(@"\\nas\share\", Win));
        Assert.True(FilePaths.IsTop("", Win));
        Assert.False(FilePaths.IsTop(@"C:\", Win));
    }

    [Fact]
    public void PosixParentsStopAtTheRoot()
    {
        Assert.Equal("/srv", RemotePath.Parent("/srv/app"));
        Assert.Equal("/srv", RemotePath.Parent("/srv/app/"));
        Assert.Equal("/", RemotePath.Parent("/srv"));
        Assert.Equal("/", RemotePath.Parent("/"));
        Assert.Equal("/srv/a b", RemotePath.Join("/srv", "a b"));
        Assert.Equal("/a", RemotePath.Join("/", "a"));
        Assert.True(FilePaths.IsTop("/", Posix));
    }

    [Fact]
    public void CrumbsRunFromTheTop()
    {
        Assert.Equal(
            [new Crumb("This PC", ""), new Crumb("C:", @"C:\"), new Crumb("Users", @"C:\Users"), new Crumb("nk", @"C:\Users\nk")],
            FilePaths.Crumbs(@"C:\Users\nk", Win));
        Assert.Equal([new Crumb("This PC", "")], FilePaths.Crumbs("", Win));
        Assert.Equal(
            [new Crumb("This PC", ""), new Crumb(@"\\nas\share", @"\\nas\share\"), new Crumb("a", @"\\nas\share\a")],
            FilePaths.Crumbs(@"\\nas\share\a", Win));
        Assert.Equal([new Crumb("/", "/"), new Crumb("srv", "/srv"), new Crumb("app", "/srv/app")], RemotePath.Crumbs("/srv/app"));
        Assert.Equal("C:", FilePaths.Name(@"C:\", Win));
        Assert.Equal("nk", FilePaths.Name(@"C:\Users\nk", Win));
        Assert.Equal("This PC", FilePaths.Name("", Win));
        Assert.Equal(@"C:\a", FilePaths.Join(@"C:\", "a", Win));
        Assert.Equal(@"C:\a\b", FilePaths.Join(@"C:\a", "b", Win));
    }

    [Fact]
    public void InsideAFolder()
    {
        Assert.True(RemotePath.IsSameOrInside("/srv/app", "/srv/app"));
        Assert.True(RemotePath.IsSameOrInside("/srv/app/x", "/srv/app/"));
        Assert.False(RemotePath.IsSameOrInside("/srv/apple", "/srv/app"));
        Assert.False(RemotePath.IsSameOrInside("/srv", "/srv/app"));
        Assert.True(FilePaths.IsSameOrInside(@"c:\data\x", @"C:\Data", Win), "Windows ignores case");
        Assert.False(FilePaths.IsSameOrInside(@"C:\Database", @"C:\Data", Win));
        Assert.True(FilePaths.IsSameOrInside(@"D:\x", "", Win), "everything is under This PC");
    }

    [Fact]
    public void AServerNameBecomesALocalNameOnlyIfWindowsReadsItAsIs()
    {
        Assert.Equal("fine.txt", RemotePath.SafeLocalName("fine.txt"));
        Assert.Equal(".bashrc", RemotePath.SafeLocalName(".bashrc"));
        Assert.Equal("отчёт 2.pdf", RemotePath.SafeLocalName("отчёт 2.pdf"));
        string[] refused =
        [
            "", ".", "..", "../x", @"..\..\evil.exe", "a/b", "\u202Etxt.exe", "a\u0000b",
            "C:evil", "notes.txt:hidden", "CON", "con.txt", "Nul", "COM1.log", "lpt9", "CONIN$",
            "trailing.", "trailing ", "what?", "a*b", "<x>", "pipe|d", "quote\"d", new string('a', 256),
        ];
        foreach (var name in refused) Assert.Null(RemotePath.SafeLocalName(name));
        Assert.Equal("CONSOLE.txt", RemotePath.SafeLocalName("CONSOLE.txt"));
    }

    [Fact]
    public void TypedNamesFollowTheSideTheyLandOn()
    {
        Assert.Null(FileNames.Problem("  new  ", Posix));
        Assert.Equal("new", FileNames.Clean("  new  "));
        Assert.NotNull(FileNames.Problem("", Posix));
        Assert.NotNull(FileNames.Problem("a/b", Posix));
        Assert.NotNull(FileNames.Problem("..", Posix));
        Assert.Null(FileNames.Problem("a:b", Posix));
        Assert.NotNull(FileNames.Problem("a:b", Win));
        Assert.NotNull(FileNames.Problem(@"a\b", Win));
        Assert.NotNull(FileNames.Problem("aux", Win));
        Assert.NotNull(FileNames.Problem("dot.", Win));
    }

    [Fact]
    public void HiddenCharactersShowAsTheirCodes()
    {
        Assert.Equal("⟦U+202E⟧txt.exe", UntrustedText.Visible("\u202Etxt.exe"));
        Assert.Equal("a/b⟦U+001B⟧[2J", UntrustedText.Visible("a/b\u001B[2J"));
        Assert.Equal("خانه\u200Cها", UntrustedText.Visible("خانه\u200Cها"));
        Assert.Equal("👩\u200D💻", UntrustedText.Visible("👩\u200D💻"));
        Assert.Equal("a b", UntrustedText.SingleLine("a\nb\u202E", 10));
        Assert.Equal("ab", UntrustedText.Visible("abc", limit: 2));
        Assert.Equal("rwxr-x---", RemotePath.ModeString(Convert.ToUInt32("750", 8)));
        Assert.Equal("644", RemotePath.Octal(Convert.ToUInt32("644", 8)));
    }
}
