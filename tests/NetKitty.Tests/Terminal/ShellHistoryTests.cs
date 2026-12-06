using System.Text;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Terminal;
using Xunit;

namespace NetKitty.Tests.Terminal;

/// Fixtures only: no history file from this machine or any real server is read.
public class ShellHistoryTests : IDisposable
{
    readonly string scratch = Directory.CreateTempSubdirectory("nk-shell-history-").FullName;
    public void Dispose() => Directory.Delete(scratch, true);

    static byte[] Data(string text) => Encoding.UTF8.GetBytes(text);
    static DateTimeOffset At(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds);

    [Fact]
    public void BashPlainAndWithTimestamps()
    {
        var parsed = ShellHistory.ParseBash(Data("ls -la\n\n#1700000000\nsudo apt update\r\n  git status  \n#nope\n"));
        Assert.Equal(["ls -la", "sudo apt update", "git status", "#nope"], parsed.Select(p => p.Command));
        Assert.Null(parsed[0].Date);
        Assert.Equal(At(1_700_000_000), parsed[1].Date);
        Assert.Null(parsed[2].Date);
    }

    [Fact]
    public void ZshExtendedWithCommandsOverSeveralLines()
    {
        var text = string.Join("\n",
            ": 1700000000:0;cd /srv",
            ": 1700000100:3;for f in *.log; do\\",
            "  gzip \"$f\"\\",
            "done",
            ": 1700000200:0;echo \"a\\\\\"",
            "plain line",
            ": bad header;still a command",
            "");
        var parsed = ShellHistory.ParseZsh(Data(text));
        Assert.Equal([
            "cd /srv",
            "for f in *.log; do\n  gzip \"$f\"\ndone",
            "echo \"a\\\\\"",
            "plain line",
            ": bad header;still a command",
        ], parsed.Select(p => p.Command));
        Assert.Equal(At(1_700_000_100), parsed[1].Date);
        Assert.Null(parsed[3].Date);
    }

    [Fact]
    public void ZshLineEndingInTwoBackslashesDoesNotContinue()
    {
        var parsed = ShellHistory.ParseZsh(Data("echo a\\\\\nls\n"));
        Assert.Equal(["echo a\\\\", "ls"], parsed.Select(p => p.Command));
    }

    [Fact]
    public void ZshMetafiedBytesAreRestored()
    {
        // "é" is C3 A9; zsh writes A9 as 83 89 (0x89 ^ 0x20 = 0xA9).
        var bytes = Data(": 1700000000:0;echo caf").Concat(new byte[] { 0xC3, 0x83, 0x89 }).Concat(Data("\n")).ToArray();
        Assert.Equal(["echo café"], ShellHistory.ParseZsh(bytes).Select(p => p.Command));
    }

    [Fact]
    public void FishEntriesWithTimesAndEscapes()
    {
        var text = "- cmd: make test\n  when: 1700000000\n  paths:\n    - Makefile\n"
            + "- cmd: echo a\\\\b\\nsecond\n  when: 1700000100\n- cmd: ls\n";
        var parsed = ShellHistory.ParseFish(Data(text));
        Assert.Equal(["make test", "echo a\\b\nsecond", "ls"], parsed.Select(p => p.Command));
        Assert.Equal(At(1_700_000_000), parsed[0].Date);
        Assert.Equal(At(1_700_000_100), parsed[1].Date);
        Assert.Null(parsed[2].Date);
    }

    [Fact]
    public void ControlCharactersAndJunkAreLeftOut()
    {
        var text = "echo ok\nprintf '\u001B]52;c;aGk=\u0007'\nbad\u009B31m\n" + new string('x', 5000) + "\n";
        var bytes = Data(text).Concat(new byte[] { 0xFF, 0xFE }).Concat(Data("\n")).ToArray();
        Assert.Equal(["echo ok"], ShellHistory.ParseBash(bytes).Select(p => p.Command));
        Assert.Equal("a\tb", ShellHistory.Clean("a\tb"));
        Assert.Null(ShellHistory.Clean("   "));
    }

    [Fact]
    public void MergeIsNewestFirstAndEachCommandOnce()
    {
        ShellHistoryLine[] zsh = [new("make", At(100)), new("ls", At(300)), new("make", At(500))];
        // Bash has no times: its lines take the file's date, in file order.
        ShellHistoryLine[] bash = [new("top", null), new("ls", null), new("df -h", null)];
        var merged = ShellHistory.Merge([new(zsh, At(600)), new(bash, At(400))]);
        Assert.Equal(["make", "df -h", "ls", "top"], merged.Select(e => e.Command));
        Assert.Equal(At(500), merged[0].Date);
        Assert.Equal(["df -h", "ls"], ShellHistory.Merge([new(bash, null)], limit: 2).Select(e => e.Command));
        Assert.Equal(["df -h"], ShellHistory.Matching(merged, "DF").Select(e => e.Command));
        Assert.Equal(4, ShellHistory.Matching(merged, "").Count);
    }

    [Fact]
    public async Task LoadsTheFilesFromHomeAndLeavesNothingBehind()
    {
        var server = new HistoryServer(new()
        {
            ["/home/ops/.zsh_history"] = (Data(": 1700000000:0;uptime\n: 1700000500:0;journalctl -f\n"), 1_700_000_600),
            ["/home/ops/.bash_history"] = (Data("uptime\nfree -m\n"), 1_600_000_000),
            ["/home/ops/.local/share/fish/fish_history"] = (Data("- cmd: htop\n  when: 1700000400\n"), 1_700_000_400),
        });
        var loaded = await ShellHistory.LoadAsync(server, scratch);
        Assert.Equal([".zsh_history", ".bash_history", "fish_history"], loaded.Files);
        Assert.Equal(["journalctl -f", "htop", "uptime", "free -m"], loaded.Entries.Select(e => e.Command));
        Assert.Empty(loaded.Skipped);
        // The downloads are gone once read.
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch));
    }

    [Fact]
    public async Task MissingHugeAndOddFilesAreSkipped()
    {
        var server = new HistoryServer(
            new() { ["/home/ops/.bash_history"] = (Data("ls\n"), 0), ["/home/ops/.zsh_history"] = (Data(""), 0) },
            sizes: new() { ["/home/ops/.bash_history"] = ShellHistory.FileLimit + 1 },
            kinds: new() { ["/home/ops/.zsh_history"] = RemoteEntryKind.Directory });
        var loaded = await ShellHistory.LoadAsync(server, scratch);
        Assert.Empty(loaded.Entries);
        Assert.Equal([".zsh_history is not a file", ".bash_history is over 8 MB"], loaded.Skipped);
        Assert.Empty(server.Downloads);
    }

    [Fact]
    public async Task AFailedDownloadIsSkippedAndCleanedUp()
    {
        var server = new HistoryServer(new() { ["/home/ops/.bash_history"] = (Data("ls\n"), 0) }) { FailDownloads = true };
        var loaded = await ShellHistory.LoadAsync(server, scratch);
        Assert.Equal([".bash_history could not be read"], loaded.Skipped);
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch));
    }

    [Fact]
    public async Task TheCacheKeepsEachHostUntilCleared()
    {
        var cache = new HostHistoryCache();
        var server = new HistoryServer(new() { ["/home/ops/.bash_history"] = (Data("whoami\n"), 0) });
        var gate = new TaskCompletionSource();
        var load = cache.Load("h1", async () => { await gate.Task; return server; }, scratch);
        Assert.IsType<HostHistoryState.Loading>(cache.State("h1"));
        Assert.Same(Task.CompletedTask, cache.Load("h1", () => Task.FromResult<IHistoryFileServer>(server), scratch));
        gate.SetResult();
        await load;
        var loaded = Assert.IsType<HostHistoryState.Loaded>(cache.State("h1"));
        Assert.Equal(["whoami"], loaded.Result.Entries.Select(e => e.Command));
        Assert.True(server.Closed);
        Assert.Null(cache.State("h2"));
        cache.Clear();
        Assert.Null(cache.State("h1"));
    }

    [Fact]
    public async Task AFailureToOpenIsShownAndClearingDropsALoadInFlight()
    {
        var cache = new HostHistoryCache();
        await cache.Load("h1", () => throw new CoreException.Network("offline"), scratch);
        var failed = Assert.IsType<HostHistoryState.Failed>(cache.State("h1"));
        Assert.Contains("offline", failed.Message);

        var gate = new TaskCompletionSource();
        var server = new HistoryServer(new());
        var load = cache.Load("h2", async () => { await gate.Task; return server; }, scratch);
        cache.Clear();
        gate.SetResult();
        await load;
        Assert.Null(cache.State("h2"));
    }
}

/// A server whose home holds the given files. Anything else does not exist.
sealed class HistoryServer(
    Dictionary<string, (byte[] Data, uint Modified)> files,
    Dictionary<string, ulong>? sizes = null,
    Dictionary<string, RemoteEntryKind>? kinds = null) : IHistoryFileServer
{
    readonly object gate = new();
    readonly List<string> downloads = [];
    bool closed;

    public bool FailDownloads { get; init; }
    public IReadOnlyList<string> Downloads { get { lock (gate) return downloads.ToList(); } }
    public bool Closed { get { lock (gate) return closed; } }

    public Task<string> Canonicalize(string path) => Task.FromResult("/home/ops");

    public Task<RemoteEntry> Stat(string path)
    {
        if (!files.TryGetValue(path, out var file)) throw new CoreException.NotFound();
        return Task.FromResult(new RemoteEntry(
            Name: Path.GetFileName(path), Path: path, Kind: kinds?.GetValueOrDefault(path) ?? RemoteEntryKind.File,
            Size: sizes?.GetValueOrDefault(path) is { } size and > 0 ? size : (ulong)file.Data.Length,
            Permissions: 0x180, ModifiedSecs: file.Modified, UnsafeName: false));
    }

    public async Task Download(string remotePath, string localPath, CancellationToken cancellation)
    {
        if (!files.TryGetValue(remotePath, out var file)) throw new CoreException.NotFound();
        lock (gate) downloads.Add(remotePath);
        await File.WriteAllBytesAsync(localPath, file.Data, cancellation);
        if (FailDownloads) throw new IOException("disk full");
    }

    public Task Close()
    {
        lock (gate) closed = true;
        return Task.CompletedTask;
    }
}
