using NetKitty.Core.Ffi;
using NetKitty.Logic.Sftp;
using Xunit;

namespace NetKitty.Tests.Sftp;

/// Copies in every direction, the queue they wait in, and the two panes that start them.
public class TransferTests : IDisposable
{
    readonly TempFolder staging = new();
    readonly TempFolder local = new();

    public void Dispose()
    {
        staging.Dispose();
        local.Dispose();
    }

    (SftpTabModel Tab, FakeConnector Connector) Tab(Dictionary<string, ISftpSession> hosts)
    {
        var connector = new FakeConnector(hosts);
        HostRecord[] records = [.. hosts.Keys.Select(id => TestData.Host("label-" + id, id + ".example") with { Id = id })];
        var tab = new SftpTabModel(records, _ => connector, () => new LocalFileSource(local.Path), UiDispatcher.Inline);
        tab.Copier.StagingRoot = staging.Path;
        return (tab, connector);
    }

    async Task<FilePaneModel> Pane(ISftpSession session, string host)
    {
        var pane = new FilePaneModel(host, host, _ => Task.FromResult<IFileSource>(new RemoteFileSource(host, session)));
        await pane.StartAsync();
        return pane;
    }

    FileCopier Copier(TransferQueue? queue = null) =>
        new(queue ?? new TransferQueue(UiDispatcher.Inline)) { StagingRoot = staging.Path };

    async Task<CopyResult> CopyIn(FilePaneModel target, IReadOnlyList<FileEntry> entries, FilePaneModel source,
        ConflictChoice choice = ConflictChoice.Replace, FileCopier? copier = null)
    {
        var result = await (copier ?? Copier()).CopyAsync(source.Files!, entries, target.Files!, target.Path,
            target.Entries.Select(entry => entry.Name), choice);
        await target.RefreshAsync();
        return result;
    }

    // Names and progress

    [Fact]
    public void KeepBothNamesAsExplorerAndFinderDo()
    {
        Assert.Equal("a.txt", RemoteCopy.KeepBothName("a.txt", new HashSet<string>()));
        Assert.Equal("a 2.txt", RemoteCopy.KeepBothName("a.txt", new HashSet<string> { "a.txt" }));
        Assert.Equal("a 3.txt", RemoteCopy.KeepBothName("a.txt", new HashSet<string> { "a.txt", "a 2.txt" }));
        Assert.Equal("logs 2", RemoteCopy.KeepBothName("logs", new HashSet<string> { "logs" }));
        Assert.Equal(".bashrc 2", RemoteCopy.KeepBothName(".bashrc", new HashSet<string> { ".bashrc" }));
        Assert.Equal("a.tar 2.gz", RemoteCopy.KeepBothName("a.tar.gz", new HashSet<string> { "a.tar.gz" }));
    }

    [Fact]
    public void ThePlanSkipsReplacesOrKeepsBoth()
    {
        string[] names = ["a", "b", "a"];
        Assert.Equal([null, "b", null], RemoteCopy.Plan(names, ["a"], ConflictChoice.Skip));
        Assert.Equal(["a", "b", "a"], RemoteCopy.Plan(names, ["a"], ConflictChoice.Replace));
        Assert.Equal(["a 2", "b", "a 3"], RemoteCopy.Plan(names, ["a"], ConflictChoice.KeepBoth));
        // Windows names ignore case, so `A` is taken by `a` on this PC but not on a host.
        Assert.Equal(["A 2"], RemoteCopy.Plan(["A"], ["a"], ConflictChoice.KeepBoth, PathStyle.Windows));
        Assert.Equal(["A"], RemoteCopy.Plan(["A"], ["a"], ConflictChoice.KeepBoth, PathStyle.Posix));
        Assert.Equal(["A.TXT"], RemoteCopy.Collisions(["A.TXT", "b"], ["a.txt"], PathStyle.Windows));
        Assert.Empty(RemoteCopy.Collisions(["A.TXT"], ["a.txt"], PathStyle.Posix));
    }

    [Fact]
    public void ProgressFillsInTwoHalves()
    {
        Assert.Equal((50UL, (ulong?)200), RemoteCopy.Progress(false, 50, 100));
        Assert.Equal((150UL, (ulong?)200), RemoteCopy.Progress(true, 50, 100));
        Assert.Equal((200UL, (ulong?)200), RemoteCopy.Progress(true, 100, 100));
        Assert.Null(RemoteCopy.Progress(false, 5, null).Total);
        Assert.Equal(ulong.MaxValue, RemoteCopy.Progress(true, 1, ulong.MaxValue).Total);
    }

    [Fact]
    public void ADragNamesAPaneAndItsRows()
    {
        var payload = new SftpDragPayload(Guid.NewGuid(), ["/srv/a b.txt", "/srv/c"]);
        var decoded = SftpDragPayload.Decode(payload.Encode());
        Assert.NotNull(decoded);
        Assert.Equal(payload.Pane, decoded.Pane);
        Assert.Equal(payload.Rows, decoded.Rows);
        Assert.Null(SftpDragPayload.Decode("nope"));
        Assert.Null(SftpDragPayload.Decode(null));
    }

    // Copies between hosts

    [Fact]
    public async Task AFileGoesFromOneHostToAnotherAndLeavesNothingOnThisPC()
    {
        var a = new MemorySftp("/home/a", files: new() { ["/home/a/report.pdf"] = "pdf" });
        var b = new MemorySftp("/home/b");
        var source = await Pane(a, "a");
        var target = await Pane(b, "b");
        var queue = new TransferQueue(UiDispatcher.Inline);
        var result = await CopyIn(target, source.Entries, source, copier: Copier(queue));
        Assert.True(result.IsClean);
        Assert.Equal("pdf", b.Content("/home/b/report.pdf"));
        var item = Assert.Single(queue.Items);
        Assert.Equal(TransferDirection.Copy, item.Direction);
        Assert.Equal(TransferState.Finished, item.State);
        Assert.Equal(1.0, item.Fraction);
        Assert.Contains(target.Entries, entry => entry.Name == "report.pdf");
        Assert.All(a.StagedAt, path => Assert.StartsWith(staging.Path, path));
        Assert.DoesNotContain("report", a.StagedAt[0]);
        Assert.True(staging.IsEmpty, "and was deleted once sent");
    }

    [Fact]
    public async Task AFolderIsCopiedWithEverythingInIt()
    {
        var a = new MemorySftp("/home/a", ["/home/a/site", "/home/a/site/css"],
            new() { ["/home/a/site/index.html"] = "i", ["/home/a/site/css/a.css"] = "c" });
        var b = new MemorySftp("/srv");
        var queue = new TransferQueue(UiDispatcher.Inline);
        await CopyIn(await Pane(b, "b"), (await Pane(a, "a")).Entries, await Pane(a, "a"), copier: Copier(queue));
        Assert.True(b.IsFolder("/srv/site/css"));
        Assert.Equal("i", b.Content("/srv/site/index.html"));
        Assert.Equal("c", b.Content("/srv/site/css/a.css"));
        Assert.Equal(2, queue.Items.Count);
        Assert.True(staging.IsEmpty);
    }

    [Fact]
    public async Task CollisionsAndTheThreeChoices()
    {
        var a = new MemorySftp("/a", files: new() { ["/a/x.txt"] = "new" });
        var b = new MemorySftp("/b", files: new() { ["/b/x.txt"] = "old" });
        var source = await Pane(a, "a");
        var target = await Pane(b, "b");
        var queue = new TransferQueue(UiDispatcher.Inline);
        await CopyIn(target, source.Entries, source, ConflictChoice.Skip, Copier(queue));
        Assert.Equal("old", b.Content("/b/x.txt"));
        Assert.Empty(queue.Items);
        await CopyIn(target, source.Entries, source, ConflictChoice.KeepBoth);
        Assert.Equal("old", b.Content("/b/x.txt"));
        Assert.Equal("new", b.Content("/b/x 2.txt"));
        await CopyIn(target, source.Entries, source, ConflictChoice.Replace);
        Assert.Equal("new", b.Content("/b/x.txt"));
    }

    [Fact]
    public async Task AHostileNameFromOneServerNeverBecomesAPathOnTheOther()
    {
        var a = new MemorySftp("/a", ["/a/dir"], new() { ["/a/dir/ok"] = "1" });
        var b = new MemorySftp("/b");
        var source = await Pane(a, "a");
        var target = await Pane(b, "b");
        FileEntry[] hostile =
        [
            Remote.File("../../etc/passwd", "/a/dir/ok"),
            Remote.File("\u202Etxt.exe", "/a/x"),
            FileEntry.FromRemote(Remote.Unsafe("a/b")),
            FileEntry.FromRemote(Remote.Entry("fifo", "/a/fifo", RemoteEntryKind.Other)),
        ];
        var result = await CopyIn(target, hostile, source);
        Assert.Equal(4, result.Refused.Count);
        Assert.Empty(b.Uploads);
        // A name legal on Linux but not on Windows still goes host to host: it never lands here.
        var colon = new MemorySftp("/c", files: new() { ["/c/a:b"] = "1" });
        await CopyIn(target, (await Pane(colon, "c")).Entries, await Pane(colon, "c"));
        Assert.Equal("1", b.Content("/b/a:b"));
    }

    [Fact]
    public async Task AFolderCantBeCopiedIntoItselfOnOneHost()
    {
        var a = new MemorySftp("/a", ["/a/dir"], new() { ["/a/dir/f"] = "1" });
        var left = await Pane(a, "same");
        var right = await Pane(a, "same");
        await right.NavigateAsync("/a/dir");
        var result = await CopyIn(right, left.Entries, left);
        Assert.Equal(["dir (into itself)"], result.Refused);
        Assert.False(a.IsFolder("/a/dir/dir"));
    }

    [Fact]
    public async Task CopiesWithinOneHostKeepBoth()
    {
        var a = new MemorySftp("/a", ["/a/b"], new() { ["/a/f.txt"] = "1" });
        var left = await Pane(a, "same");
        var right = await Pane(a, "same");
        var file = left.Entries.Where(entry => entry.Name == "f.txt").ToList();
        var queue = new TransferQueue(UiDispatcher.Inline);
        await CopyIn(right, file, left, ConflictChoice.Replace, Copier(queue));
        Assert.Empty(queue.Items); // a file over itself is left alone
        await CopyIn(right, file, left, ConflictChoice.KeepBoth);
        Assert.Equal("1", a.Content("/a/f 2.txt"));
        await right.NavigateAsync("/a/b");
        await CopyIn(right, file, left);
        Assert.Equal("1", a.Content("/a/b/f.txt"));
    }

    [Fact]
    public async Task CancellingAfterTheDownloadNeverUploads()
    {
        var a = new MemorySftp("/a", files: new() { ["/a/big"] = "x" });
        var b = new MemorySftp("/b");
        var source = await Pane(a, "a");
        var target = await Pane(b, "b");
        var queue = new TransferQueue(UiDispatcher.Inline);
        a.DuringDownload = () =>
        {
            queue.Items[0].Cancel();
            return Task.CompletedTask;
        };
        await CopyIn(target, source.Entries, source, copier: Copier(queue));
        Assert.Equal(TransferState.Cancelled, queue.Items[0].State);
        Assert.Empty(b.Uploads);
        Assert.True(staging.IsEmpty);
    }

    [Fact]
    public async Task AFailedDownloadIsShownAndCleanedUp()
    {
        var a = new MemorySftp("/a", files: new() { ["/a/f"] = "x" }) { DownloadError = new CoreException.Ssh("permission denied") };
        var b = new MemorySftp("/b");
        var queue = new TransferQueue(UiDispatcher.Inline);
        var source = await Pane(a, "a");
        await CopyIn(await Pane(b, "b"), source.Entries, source, copier: Copier(queue));
        Assert.Equal(TransferState.Failed, queue.Items[0].State);
        Assert.Equal("Permission denied.", queue.Items[0].StatusText);
        Assert.True(staging.IsEmpty);
    }

    // Local and remote

    [Fact]
    public async Task UploadAndDownloadBetweenThisPCAndAHost()
    {
        local.Write("up.txt", "hello");
        local.Write(Path.Combine("tree", "inner", "deep.txt"), "deep");
        var host = new MemorySftp("/home/u", files: new() { ["/home/u/down.txt"] = "from host" });
        var (tab, connector) = Tab(new() { ["h"] = host });
        await tab.StartAsync();
        await tab.ShowAsync(PaneSource.Host("h"), PaneSide.Right);
        var left = tab.Panes.Left!;
        var right = tab.Panes.Right!;
        Assert.Equal(["h"], connector.Opened);
        Assert.Equal("label-h", right.Title);
        Assert.Equal("Upload to “label-h”", tab.SendTitle(left));
        Assert.Equal("Download to Local", tab.SendTitle(right));

        var result = await tab.SendAsync(left, left.Entries.Where(entry => entry.Name is "up.txt" or "tree").ToList(), right);
        Assert.True(result.IsClean);
        Assert.Equal("hello", host.Content("/home/u/up.txt"));
        Assert.Equal("deep", host.Content("/home/u/tree/inner/deep.txt"));
        Assert.All(tab.Transfers.Items, item => Assert.Equal(TransferDirection.Upload, item.Direction));
        Assert.Contains(right.Entries, entry => entry.Name == "tree");

        Assert.Equal(["up.txt"], await tab.CollisionsAsync(right, ["up.txt", "other"]));
        await tab.SendAsync(right, right.Entries.Where(entry => entry.Name == "down.txt").ToList(), left);
        Assert.Equal("from host", File.ReadAllText(local.Combine("down.txt")));
        Assert.Contains(left.Entries, entry => entry.Name == "down.txt");
        Assert.Equal(TransferDirection.Download, tab.Transfers.Items[0].Direction);

        // Download… into a folder of the user's choosing, and Upload… from Explorer.
        var chosen = local.Folder("chosen");
        Assert.Empty(await tab.CollisionsInLocalFolderAsync(chosen, ["down.txt"]));
        await tab.DownloadAsync(right, right.Entries.Where(entry => entry.Name == "down.txt").ToList(), chosen);
        Assert.Equal("from host", File.ReadAllText(Path.Combine(chosen, "down.txt")));
        Assert.Equal(["down.txt"], await tab.CollisionsInLocalFolderAsync(chosen, ["down.txt"]));
        var dropped = local.Write(Path.Combine("elsewhere", "dropped.txt"), "dropped");
        await tab.ImportAsync([dropped], right, ConflictChoice.Replace);
        Assert.Equal("dropped", host.Content("/home/u/dropped.txt"));
    }

    [Fact]
    public async Task ADragFromOnePaneIsLookedUpInThatPane()
    {
        local.Write("a.txt", "a");
        var (tab, _) = Tab(new() { ["h"] = new MemorySftp("/h") });
        await tab.StartAsync();
        var left = tab.Panes.Left!;
        var row = left.Entries.Single(entry => entry.Name == "a.txt").RowId;
        var resolved = tab.ResolveDrag(new SftpDragPayload(left.Id, [row, "made-up"]));
        Assert.NotNull(resolved);
        Assert.Same(left, resolved.Value.Pane);
        Assert.Equal(["a.txt"], resolved.Value.Entries.Select(entry => entry.Name));
        Assert.Null(tab.ResolveDrag(new SftpDragPayload(Guid.NewGuid(), [row])));
    }

    // The queue

    [Fact]
    public async Task TheQueueRunsAFewAtATimeAndCancelsWaitingOnes()
    {
        local.Write("1.txt", "1");
        local.Write("2.txt", "2");
        local.Write("3.txt", "3");
        local.Write("4.txt", "4");
        var host = new MemorySftp("/h") { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var (tab, _) = Tab(new() { ["h"] = host });
        tab.Transfers.MaxConcurrent = 2;
        await tab.StartAsync();
        await tab.ShowAsync(PaneSource.Host("h"), PaneSide.Right);
        var left = tab.Panes.Left!;
        var sending = tab.SendAsync(left, left.Entries, tab.Panes.Right!);
        await WaitFor(() => tab.Transfers.Items.Count == 4 && host.Running == 2);
        Assert.Equal(4, tab.Transfers.ActiveCount);
        var waiting = tab.Transfers.Items.Where(item => item.State == TransferState.Queued).ToList();
        Assert.Equal(2, waiting.Count);
        waiting[0].Cancel();
        Assert.Equal(TransferState.Cancelled, waiting[0].State);
        host.Gate.SetResult();
        await sending;
        Assert.Equal(2, host.MostAtOnce);
        Assert.Equal(3, host.Uploads.Count);
        Assert.Equal(3, tab.Transfers.Items.Count(item => item.IsFinished));
        Assert.Equal(0, tab.Transfers.ActiveCount);
        tab.Transfers.ClearFinished();
        Assert.Empty(tab.Transfers.Items);
        Assert.False(tab.Transfers.HasItems);
    }

    [Fact]
    public async Task CancellingARunningTransferEndsItAsCancelled()
    {
        var queue = new TransferQueue(UiDispatcher.Inline);
        var item = new TransferItem("big.iso", TransferDirection.Download);
        var started = new TaskCompletionSource();
        var done = queue.Enqueue(item, async (progress, cancel) =>
        {
            progress(10, 100);
            started.SetResult();
            await Task.Delay(Timeout.Infinite, cancel);
            return 0;
        });
        await started.Task;
        Assert.Equal(TransferState.Running, item.State);
        item.Cancel();
        await done;
        Assert.Equal(TransferState.Cancelled, item.State);
        Assert.Equal("Cancelled", item.StatusText);
        item.Update(100, 100);
        Assert.NotEqual(100UL, item.Done); // late progress does not move a finished bar
    }

    [Fact]
    public async Task ProgressIsThrottledButTheEndIsExact()
    {
        var queue = new TransferQueue(UiDispatcher.Inline);
        var item = new TransferItem("f", TransferDirection.Upload);
        await queue.Enqueue(item, (progress, _) =>
        {
            for (ulong i = 0; i <= 1000; i++) progress(i, 1000);
            return Task.FromResult(1000UL);
        });
        Assert.Equal(TransferState.Finished, item.State);
        Assert.Equal(1000UL, item.Done);
        Assert.Equal(100, item.Percent);
    }

    // Panes

    [Fact]
    public async Task EitherPaneCanBeThisPCOrAHost()
    {
        var made = new List<string>();
        var panes = new SftpPanes(
            new FilePaneModel(new LocalFileSource(local.Path)),
            () => new FilePaneModel(new LocalFileSource(local.Path)),
            id =>
            {
                made.Add(id);
                return id == "gone" ? null : new FilePaneModel(id, id, _ => Task.FromResult<IFileSource>(new RemoteFileSource(id, new MemorySftp("/"))));
            });
        Assert.True(panes.Left!.IsLocal);
        Assert.Null(panes.Right);

        var a = panes.Show(PaneSource.Host("a"), PaneSide.Left)!;
        await a.StartAsync();
        Assert.Equal(PaneSource.Host("a"), panes.Left.Source);
        Assert.Null(panes.Show(PaneSource.Host("a"), PaneSide.Left));
        Assert.Equal(["a"], made);

        panes.Show(PaneSource.Host("b"), PaneSide.Right);
        Assert.Equal(["a", "b"], panes.Remotes.Select(pane => pane.Source.HostId));
        Assert.Equal(PaneSide.Left, panes.SideOf(a));
        Assert.Same(a, panes.Pane(a.Id));
        Assert.Same(panes.Right, panes.Across(a));

        panes.Show(PaneSource.Local, PaneSide.Left);
        Assert.Equal(PanePhase.Closed, a.Phase);
        Assert.Same(panes.Local, panes.Left);
        Assert.Null(panes.SideOf(a));

        panes.Show(PaneSource.Local, PaneSide.Right);
        var right = panes.Right;
        Assert.NotNull(right);
        Assert.NotSame(panes.Local, right);
        panes.Show(null, PaneSide.Right);
        panes.Show(PaneSource.Local, PaneSide.Right);
        Assert.Same(right, panes.Right);

        panes.Show(PaneSource.Host("gone"), PaneSide.Right);
        Assert.Same(right, panes.Right); // a host that can't open changes nothing
    }

    [Fact]
    public async Task ClosingAHostPaneStopsItsTransfersAndClosingAllLeavesTheStartingPanes()
    {
        local.Write("f.txt", "f");
        var host = new MemorySftp("/h") { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var (tab, _) = Tab(new() { ["h"] = host, ["g"] = new MemorySftp("/g") });
        await tab.StartAsync();
        await tab.ShowAsync(PaneSource.Host("h"), PaneSide.Right);
        var sending = tab.SendAsync(tab.Panes.Left!, tab.Panes.Left!.Entries, tab.Panes.Right!);
        await WaitFor(() => host.Running == 1);
        await tab.ShowAsync(PaneSource.Host("g"), PaneSide.Right);
        Assert.True(tab.Transfers.Items[0].CancelRequested);
        // The core ends a cancelled call; the fake only lets it go.
        host.Gate.SetResult();
        await sending;
        Assert.Equal(TransferState.Cancelled, tab.Transfers.Items[0].State);
        Assert.True(host.Closed);

        await tab.ShowAsync(PaneSource.Host("h"), PaneSide.Left);
        tab.CloseRemotes();
        Assert.True(tab.Panes.Left!.IsLocal);
        Assert.Null(tab.Panes.Right);
    }

    [Fact]
    public void ThePickerFindsHostsByLabelAddressOrTag()
    {
        HostRecord[] hosts =
        [
            TestData.Host("web-10", "192.0.2.10") with { Id = "1" },
            TestData.Host("web-9", "192.0.2.9") with { Id = "2", Tags = ["prod"] },
            TestData.Host("db", "db.example") with { Id = "3" },
        ];
        var tab = new SftpTabModel(hosts, _ => null, () => new LocalFileSource(local.Path), UiDispatcher.Inline);
        Assert.Equal(["db", "web-9", "web-10"], tab.HostsMatching("").Select(host => host.Label));
        Assert.Equal(["web-9"], tab.HostsMatching("PROD").Select(host => host.Label));
        Assert.Equal(["db"], tab.HostsMatching("example").Select(host => host.Label));
        Assert.Equal("db", tab.HostTitle("3"));
        // With no core there is nothing to connect with, and the pane stays as it was.
        Assert.Null(tab.Panes.Show(PaneSource.Host("1"), PaneSide.Right));
    }

    [Fact]
    public async Task PromptsWaitForTheUsersAnswer()
    {
        var prompts = new SftpPrompts(UiDispatcher.Inline);
        var key = new PresentedHostKey("h", 22, "ssh-ed25519", "AAAA", "SHA256:abc");
        var asking = prompts.ConfirmNewHost(key);
        await WaitFor(() => prompts.Current is not null);
        Assert.Equal(key, Assert.IsType<HostKeyPrompt>(prompts.Current).Key);
        prompts.AnswerHostKey(true);
        Assert.True(await asking);
        Assert.Null(prompts.Current);

        var request = new AuthPromptRequest(AuthPromptKind.Password, "h", 22, "root", "", "", [new AuthPromptField("Password:", false)]);
        var auth = prompts.Prompt(request);
        await WaitFor(() => prompts.Current is AuthPrompt);
        prompts.CancelPending();
        Assert.IsType<AuthPromptResponse.Cancelled>(await auth);
    }

    static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }
}
