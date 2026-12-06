using System.Text;
using NetKitty.Logic.Portable;
using Xunit;

namespace NetKitty.Tests.Portable;

public class PortablePayloadTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "nk-portable-" + Guid.NewGuid().ToString("N"));
    readonly string launcher;
    readonly string app;
    readonly string cache;

    public PortablePayloadTests()
    {
        Directory.CreateDirectory(root);
        launcher = Path.Combine(root, "launcher.exe");
        File.WriteAllBytes(launcher, Encoding.ASCII.GetBytes("MZ a pretend launcher"));
        app = Path.Combine(root, "app");
        Directory.CreateDirectory(Path.Combine(app, "Assets", "Terminal"));
        File.WriteAllText(Path.Combine(app, "NetKitty.exe"), "the app");
        File.WriteAllText(Path.Combine(app, "Assets", "Terminal", "index.html"), "<html></html>");
        cache = Path.Combine(root, "cache");
    }

    public void Dispose()
    {
        foreach (var d in Directory.GetDirectories(root, "*", SearchOption.AllDirectories))
            File.SetAttributes(d, FileAttributes.Normal);
        Directory.Delete(root, true);
    }

    string Pack(string version = "1.0.0")
    {
        var exe = Path.Combine(root, $"NetKitty-Portable-{version}.exe");
        PortablePayload.Write(launcher, app, version, exe);
        return exe;
    }

    [Fact]
    public void TheExeStartsWithTheLauncherAndCarriesTheApp()
    {
        var exe = Pack();
        var bytes = File.ReadAllBytes(exe);
        Assert.StartsWith("MZ a pretend launcher", Encoding.ASCII.GetString(bytes, 0, 21));
        var info = PortablePayload.Read(exe);
        Assert.NotNull(info);
        Assert.Equal("1.0.0", info.Version);
        Assert.Equal(21, info.Offset);
        Assert.Equal(bytes.Length - 21 - PortablePayload.TrailerLength, info.Length);

        var folder = PortablePayload.Ensure(exe, info, cache);
        Assert.Equal("the app", File.ReadAllText(Path.Combine(folder, "NetKitty.exe")));
        Assert.Equal("<html></html>", File.ReadAllText(Path.Combine(folder, "Assets", "Terminal", "index.html")));
        Assert.StartsWith("app-1.0.0-", Path.GetFileName(folder));
    }

    [Fact]
    public void ALauncherWithoutAnAppIsRecognised()
    {
        Assert.Null(PortablePayload.Read(launcher));
    }

    [Fact]
    public void TheAppIsExtractedOnce()
    {
        var exe = Pack();
        var info = PortablePayload.Read(exe)!;
        var folder = PortablePayload.Ensure(exe, info, cache);
        File.WriteAllText(Path.Combine(folder, "NetKitty.exe"), "touched");
        Assert.Equal(folder, PortablePayload.Ensure(exe, info, cache));
        Assert.Equal("touched", File.ReadAllText(Path.Combine(folder, "NetKitty.exe")));
    }

    [Fact]
    public void AHalfExtractedFolderIsReplaced()
    {
        var exe = Pack();
        var info = PortablePayload.Read(exe)!;
        var folder = Path.Combine(cache, info.FolderName);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "NetKitty.exe"), "cut off");
        PortablePayload.Ensure(exe, info, cache);
        Assert.Equal("the app", File.ReadAllText(Path.Combine(folder, "NetKitty.exe")));
    }

    [Fact]
    public void ADamagedExeNeverRuns()
    {
        var exe = Pack();
        var info = PortablePayload.Read(exe)!;
        using (var stream = new FileStream(exe, FileMode.Open, FileAccess.ReadWrite))
        {
            stream.Position = info.Offset + info.Length / 2;
            var b = stream.ReadByte();
            stream.Position--;
            stream.WriteByte((byte)(b ^ 0xff));
        }
        Assert.Throws<InvalidDataException>(() => PortablePayload.Ensure(exe, info, cache));
        Assert.False(Directory.Exists(Path.Combine(cache, info.FolderName)));
        Assert.Empty(Directory.GetDirectories(cache));
    }

    [Fact]
    public void EachVersionHasItsOwnFolderAndOldOnesGo()
    {
        var first = Pack("1.0.0");
        var firstFolder = PortablePayload.Ensure(first, PortablePayload.Read(first)!, cache);
        File.WriteAllText(Path.Combine(app, "NetKitty.exe"), "the app, newer");
        var second = Pack("1.0.1");
        var secondFolder = PortablePayload.Ensure(second, PortablePayload.Read(second)!, cache);
        Assert.NotEqual(firstFolder, secondFolder);
        Directory.CreateDirectory(Path.Combine(cache, "Data"));

        PortablePayload.CleanOld(cache, secondFolder);
        Assert.False(Directory.Exists(firstFolder));
        Assert.True(Directory.Exists(secondFolder));
        Assert.True(Directory.Exists(Path.Combine(cache, "Data")));
    }

    [Fact]
    public void DataLivesNextToTheExeWhenItCan()
    {
        var beside = Path.Combine(root, "stick");
        Directory.CreateDirectory(beside);
        Assert.Equal(Path.Combine(beside, "NetKitty-Data"), PortablePayload.DataFolder(beside, cache));
        Assert.Empty(Directory.GetFiles(Path.Combine(beside, "NetKitty-Data")));
    }

    [Fact]
    public void DataGoesToTheProfileWhenTheExeFolderIsReadOnly()
    {
        if (OperatingSystem.IsWindows()) return; // read-only folders are ACLs there; the Mac checks the rule
        var locked = Path.Combine(root, "locked");
        Directory.CreateDirectory(locked);
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Assert.Equal(Path.Combine(cache, "Data"), PortablePayload.DataFolder(locked, cache));
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void AVersionMustFitTheTrailer()
    {
        Assert.Throws<ArgumentException>(() => PortablePayload.Write(launcher, app, "1.0.0-a-very-long-tag", Path.Combine(root, "x.exe")));
    }
}
