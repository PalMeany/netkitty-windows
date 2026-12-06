using NetKitty.Core.Ffi;
using NetKitty.Logic.Sftp;
using Xunit;

namespace NetKitty.Tests.Sftp;

/// A host pane over a fake SFTP session: what a hostile server can't make the app do.
public class RemoteSourceTests : IDisposable
{
    readonly TempFolder folder = new();

    public void Dispose() => folder.Dispose();

    static async Task<FilePaneModel> Browser(ISftpSession session, string host = "h")
    {
        var pane = new FilePaneModel(host, host, _ => Task.FromResult<IFileSource>(new RemoteFileSource(host, session)));
        await pane.StartAsync();
        return pane;
    }

    async Task<CopyResult> Download(FilePaneModel pane, params FileEntry[] entries)
    {
        var copier = new FileCopier(new TransferQueue(UiDispatcher.Inline));
        return await copier.CopyAsync(pane.Files!, entries, new LocalFileSource(folder.Path), folder.Path, [], ConflictChoice.Replace);
    }

    [Fact]
    public async Task RemoteBackAndForward()
    {
        var sftp = new HostileSftp(new()
        {
            ["/home/victim"] = [Remote.Entry("srv", "/srv", RemoteEntryKind.Directory)],
            ["/srv"] = [Remote.Entry("app", "/srv/app", RemoteEntryKind.Directory)],
        });
        var pane = await Browser(sftp);
        Assert.Equal(PanePhase.Ready, pane.Phase);
        Assert.Equal("/home/victim", pane.Path);
        Assert.False(pane.CanGoBack, "the first listing is not a step");
        Assert.Equal(["home", "victim"], pane.VisibleCrumbs.Select(crumb => crumb.Name));
        await pane.OpenAsync(pane.Entries[0]);
        await pane.OpenAsync(pane.Entries[0]);
        Assert.Equal("/srv/app", pane.Path);
        await pane.GoBackAsync();
        await pane.GoBackAsync();
        Assert.Equal("/home/victim", pane.Path);
        await pane.GoForwardAsync();
        Assert.Equal("/srv", pane.Path);
        Assert.True(pane.CanGoForward);
        Assert.Equal("/", pane.Rows[0].Path);
        Assert.True(pane.Rows[0].IsParent);
    }

    [Fact]
    public async Task TraversalNamesAreRefusedAndReportedVisibly()
    {
        var sftp = new HostileSftp();
        var pane = await Browser(sftp);
        var result = await Download(pane,
            Remote.File("../../../.ssh/authorized_keys"),
            Remote.File("sub/dir/x"),
            Remote.File(@"..\..\evil.exe"),
            Remote.File("\u202Etxt.exe"),
            Remote.File("C:evil.exe"),
            Remote.File("report.txt:stream"),
            Remote.File("CON"),
            Remote.File("fine.txt"));
        Assert.Equal(7, result.Refused.Count);
        Assert.Equal([folder.Combine("fine.txt")], sftp.Writes);
        Assert.Contains("⟦U+202E⟧txt.exe", result.Refused);
        Assert.StartsWith("Skipped what can’t be copied", result.Message);
    }

    [Fact]
    public async Task AHostileNameInsideAFolderDownloadIsRefusedToo()
    {
        var sftp = new HostileSftp(new()
        {
            ["/srv/dir"] =
            [
                Remote.Entry("../escape", "/srv/dir/../escape"),
                Remote.Entry("../up", "/srv/dir/../up", RemoteEntryKind.Directory),
                Remote.Entry("ok.txt", "/srv/dir/ok.txt"),
            ],
        });
        var pane = await Browser(sftp);
        var result = await Download(pane, Remote.Folder("dir"));
        Assert.Equal(2, result.Refused.Count);
        Assert.Equal([folder.Combine("dir", "ok.txt")], sftp.Writes);
        Assert.False(Directory.Exists(Path.Combine(Path.GetDirectoryName(folder.Path)!, "up")));
    }

    [Fact]
    public async Task EndlessFoldersStopAtTheDepthLimit()
    {
        var pane = await Browser(new HostileSftp(infiniteDepth: true));
        var result = await Download(pane, Remote.Folder("deeper"));
        Assert.Single(result.Refused);
    }

    [Fact]
    public async Task ADeviceOrPipeIsNeverRead()
    {
        var sftp = new HostileSftp();
        var pane = await Browser(sftp);
        var result = await Download(pane, FileEntry.FromRemote(Remote.Entry("fifo", kind: RemoteEntryKind.Other)));
        Assert.Equal(["fifo"], result.Refused);
        Assert.Empty(sftp.Writes);
    }

    [Fact]
    public async Task AnUnsafeEntryIsListedButNeverActedOn()
    {
        var sftp = new HostileSftp(new() { ["/home/victim"] = [Remote.Unsafe("a/b\u001B[2J"), Remote.Unsafe("c/d")] });
        var pane = await Browser(sftp);
        Assert.Equal(2, pane.Entries.Count);
        var hostile = pane.Entries[0];
        Assert.Equal("a/b⟦U+001B⟧[2J", hostile.DisplayName);
        Assert.Equal("", hostile.Path);
        Assert.NotEqual(pane.Entries[0].RowId, pane.Entries[1].RowId);

        var result = await Download(pane, hostile);
        Assert.Equal(["a/b⟦U+001B⟧[2J"], result.Refused);
        Assert.Empty(sftp.Writes);
        await pane.DeleteAsync([hostile]);
        await pane.RenameAsync(hostile, "x");
        await pane.SetPermissionsAsync(hostile, 511);
        Assert.False(await pane.OpenAsync(hostile));
        pane.Selection = [hostile];
        Assert.False(pane.HasSelection);
        Assert.Empty(pane.EntriesWithIds([hostile.RowId]));
        Assert.Empty(sftp.Changes); // an empty path must never reach the server
    }

    [Fact]
    public void APathListedTwiceIsOneRow()
    {
        var clean = RemoteFileSource.Clean([Remote.Entry("a", "/srv/a"), Remote.Entry("a", "/srv/a"), Remote.Entry("..", "/srv/.."), Remote.Entry(".", "/srv/.")]);
        Assert.Equal(["/srv/a"], clean.Select(entry => entry.Path));
    }

    [Fact]
    public async Task ALinkInsideAnUploadedFolderIsNotFollowed()
    {
        var tree = folder.Folder("tree");
        folder.Write(Path.Combine("tree", "file.txt"), "x");
        if (!TempFolder.TryLink(Path.Combine(tree, "loop"), tree, directory: true)) return;
        var sftp = new MemorySftp("/home/victim");
        var tab = new SftpTabModel([], _ => new FakeConnector(new() { ["h"] = sftp }), () => new LocalFileSource(folder.Path), UiDispatcher.Inline);
        await tab.ShowAsync(PaneSource.Host("h"), PaneSide.Right);
        await tab.ImportAsync([tree], tab.Panes.Right!);
        Assert.Equal(["/home/victim/tree/file.txt"], sftp.Uploads);
    }

    [Fact]
    public async Task AFolderDownloadMergesButAFileInTheWayIsRefused()
    {
        folder.Write("taken", "");
        folder.Folder("existing");
        var sftp = new HostileSftp(new() { ["/srv/existing"] = [Remote.Entry("a.txt", "/srv/existing/a.txt")] });
        var pane = await Browser(sftp);
        var result = await Download(pane, Remote.Folder("existing"), Remote.Folder("taken"));
        Assert.Equal(["taken"], result.Refused);
        Assert.Equal([folder.Combine("existing", "a.txt")], sftp.Writes);
    }

    [Fact]
    public async Task CancellingBeforeAnythingStartedReturnsToClosed()
    {
        var pane = new FilePaneModel("h", "h", _ => new TaskCompletionSource<IFileSource>().Task);
        Assert.Equal(PanePhase.Connecting, pane.Phase);
        pane.CancelConnecting();
        Assert.Equal(PanePhase.Closed, pane.Phase);
    }

    [Fact]
    public async Task CancellingWhileConnectingClosesAndALateConnectionIsDropped()
    {
        var opened = new TaskCompletionSource<IFileSource>();
        var pane = new FilePaneModel("h", "h", cancel =>
        {
            cancel.Register(() => opened.TrySetException(new CoreException.Cancelled()));
            return opened.Task;
        });
        var start = pane.StartAsync();
        pane.CancelConnecting();
        await start;
        Assert.Equal(PanePhase.Closed, pane.Phase);
        Assert.Null(pane.Failure);
    }

    [Fact]
    public async Task AFailedConnectionSaysWhyAndCanRetry()
    {
        var tries = 0;
        var sftp = new MemorySftp("/home/a");
        var pane = new FilePaneModel("h", "h", _ => ++tries == 1
            ? Task.FromException<IFileSource>(new CoreException.AuthFailed([SshAuthKind.Password], [SshAuthKind.Password, SshAuthKind.PublicKey], false))
            : Task.FromResult<IFileSource>(new RemoteFileSource("h", sftp)));
        await pane.StartAsync();
        Assert.Equal(PanePhase.Failed, pane.Phase);
        Assert.Equal("The server rejected the password. It would also accept SSH key.", pane.Failure);
        await pane.StartAsync();
        Assert.Equal(PanePhase.Ready, pane.Phase);
        Assert.Equal("/home/a", pane.Path);
        pane.Close();
        Assert.True(sftp.Closed);
        Assert.Equal(PanePhase.Closed, pane.Phase);
    }

    [Fact]
    public async Task FolderRenameDeleteAndPermissionsOnAHost()
    {
        var sftp = new MemorySftp("/home/a", ["/home/a/full"], new() { ["/home/a/x.txt"] = "1", ["/home/a/full/f"] = "2" });
        var pane = await Browser(sftp);
        Assert.True(pane.SupportsPermissions);
        Assert.Equal("-rw-r--r--", pane.Entries.Single(entry => entry.Name == "x.txt").ModeText);
        await pane.CreateFolderAsync("new");
        Assert.True(sftp.IsFolder("/home/a/new"));
        Assert.Null(pane.NameProblem("a:b"));
        await pane.RenameAsync(pane.Entries.Single(entry => entry.Name == "x.txt"), "y.txt");
        Assert.Equal("1", sftp.Content("/home/a/y.txt"));
        await pane.SetPermissionsAsync(pane.Entries.Single(entry => entry.Name == "y.txt"), Convert.ToUInt32("4755", 8));
        Assert.Equal(("/home/a/y.txt", Convert.ToUInt32("755", 8)), sftp.Chmods.Single());
        await pane.DeleteAsync(pane.Entries.Where(entry => entry.Name is "full" or "new").ToList());
        Assert.Equal("Folder not empty.", pane.ErrorMessage);
        Assert.Contains(pane.Entries, entry => entry.Name == "full");
        Assert.Equal("Delete “full”?", pane.DeleteQuestion(pane.Entries.Where(entry => entry.Name == "full").ToList()));
    }

    [Fact]
    public async Task AReadOvertakenByANewerOneIsDropped()
    {
        var slow = new TaskCompletionSource<IReadOnlyList<FileEntry>>();
        var source = new ScriptedSource(path => path == "/slow" ? slow.Task : Task.FromResult<IReadOnlyList<FileEntry>>([Remote.File("fast.txt", path + "/fast.txt")]));
        var pane = new FilePaneModel("h", "h", _ => Task.FromResult<IFileSource>(source));
        await pane.StartAsync();
        var first = pane.NavigateAsync("/slow");
        await pane.NavigateAsync("/fast");
        slow.SetResult([Remote.File("slow.txt", "/slow/slow.txt")]);
        await first;
        Assert.Equal("/fast", pane.Path);
        Assert.Equal(["fast.txt"], pane.Entries.Select(entry => entry.Name));
    }

    /// A source whose listings a test hands out.
    sealed class ScriptedSource(Func<string, Task<IReadOnlyList<FileEntry>>> list) : IFileSource
    {
        public FileSourceKind Kind => FileSourceKind.Remote;
        public PathStyle Style => PathStyle.Posix;
        public string SystemId => "host:scripted";
        public bool SupportsPermissions => true;
        public Task<string> HomeAsync(CancellationToken cancel = default) => Task.FromResult("/home");
        public Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken cancel = default) => list(path);
        public Task<FileEntry?> StatAsync(string path, CancellationToken cancel = default) => Task.FromResult<FileEntry?>(null);
        public Task CreateFolderAsync(string path) => Task.CompletedTask;
        public Task RenameAsync(string from, string to) => Task.CompletedTask;
        public Task DeleteAsync(FileEntry entry) => Task.CompletedTask;
        public Task SetPermissionsAsync(string path, uint mode) => Task.CompletedTask;
        public Task<ulong> ReadToLocalAsync(string path, string localPath, TransferProgress? progress, CancellationToken cancel) => Task.FromResult(0UL);
        public Task<ulong> WriteFromLocalAsync(string localPath, string path, TransferProgress? progress, CancellationToken cancel) => Task.FromResult(0UL);
        public Task CloseAsync() => Task.CompletedTask;
    }
}
