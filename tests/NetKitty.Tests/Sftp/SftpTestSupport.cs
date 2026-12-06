using NetKitty.Core.Ffi;
using NetKitty.Logic.Sftp;

namespace NetKitty.Tests.Sftp;

/// A temporary folder, deleted after the test. On Windows a file still open can't be
/// deleted, so a failed delete is retried once and then left to the system.
sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("nk-sftp-").FullName;

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public string Write(string relative, string text)
    {
        var path = Combine(relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    public string Folder(string relative) => Directory.CreateDirectory(Combine(relative)).FullName;

    public bool IsEmpty => !Directory.EnumerateFileSystemEntries(Path).Any();

    public void Dispose()
    {
        for (var tries = 0; tries < 2; tries++)
        {
            try
            {
                Directory.Delete(Path, true);
                return;
            }
            catch (IOException) { Thread.Sleep(100); }
            catch (UnauthorizedAccessException) { Thread.Sleep(100); }
        }
    }

    /// Makes a symbolic link, or returns false where the system won't let this user (Windows
    /// without Developer Mode).
    public static bool TryLink(string link, string target, bool directory)
    {
        try
        {
            if (directory) Directory.CreateSymbolicLink(link, target);
            else File.CreateSymbolicLink(link, target);
            return true;
        }
        catch (IOException) when (OperatingSystem.IsWindows()) { return false; }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows()) { return false; }
    }
}

static class Remote
{
    public static RemoteEntry Entry(string name, string? path = null, RemoteEntryKind kind = RemoteEntryKind.File, ulong? size = 1) =>
        new(name, path ?? "/srv/" + name, kind, size, null, null, false);

    /// What the core hands over for a name no file should have: no path, and flagged.
    public static RemoteEntry Unsafe(string name) => new(name, "", RemoteEntryKind.File, 1, null, null, true);

    public static FileEntry File(string name, string? path = null) => FileEntry.FromRemote(Entry(name, path));
    public static FileEntry Folder(string name, string? path = null) => FileEntry.FromRemote(Entry(name, path, RemoteEntryKind.Directory));
}

/// A server that lists whatever a test tells it to. It records every local path the app
/// asks to write, which is the thing that must never leave the chosen folder.
sealed class HostileSftp(Dictionary<string, RemoteEntry[]>? listings = null, bool infiniteDepth = false) : ISftpSession
{
    readonly object gate = new();
    readonly Dictionary<string, RemoteEntry[]> listings = listings ?? new();
    public List<string> Writes { get; } = [];
    public List<string> Uploads { get; } = [];
    public List<string> Changes { get; } = [];

    void Record(List<string> list, string path) { lock (gate) list.Add(path); }

    public Task<string> Canonicalize(string path) => Task.FromResult("/home/victim");
    public Task<RemoteEntry[]> List(string path) => Task.FromResult(
        infiniteDepth ? [Remote.Entry("deeper", path + "/deeper", RemoteEntryKind.Directory)] : listings.GetValueOrDefault(path, []));
    public Task<RemoteEntry> Stat(string path) =>
        Task.FromException<RemoteEntry>(new CoreException.Ssh("no such file"));
    public Task Mkdir(string path) => Task.CompletedTask;
    public Task Rename(string from, string to) { Record(Changes, from); return Task.CompletedTask; }
    public Task Delete(string path) { Record(Changes, path); return Task.CompletedTask; }
    public Task Chmod(string path, uint mode) { Record(Changes, path); return Task.CompletedTask; }
    public Task Close() => Task.CompletedTask;

    public Task<ulong> Upload(string localPath, string remotePath, TransferDelegate? @delegate, CancelHandle? cancel)
    {
        Record(Uploads, remotePath);
        return Task.FromResult(0UL);
    }

    public Task<ulong> Download(string remotePath, string localPath, TransferDelegate? @delegate, CancelHandle? cancel)
    {
        Record(Writes, localPath);
        System.IO.File.WriteAllText(localPath, "x");
        return Task.FromResult(1UL);
    }
}

/// A host's files in memory: folders and file contents by path. It records where files
/// went on this PC on the way through, and what was written on the server.
sealed class MemorySftp : ISftpSession
{
    readonly object gate = new();
    readonly Dictionary<string, byte[]> files;
    readonly HashSet<string> folders;
    readonly string home;
    public List<string> StagedAt { get; } = [];
    public List<string> Uploads { get; } = [];
    public List<string> Deleted { get; } = [];
    public Func<Task>? DuringDownload { get; set; }
    public Exception? DownloadError { get; set; }
    public bool Closed { get; private set; }
    /// Holds each upload until released, to watch the queue.
    public TaskCompletionSource? Gate { get; set; }
    public int Running;
    public int MostAtOnce;

    public MemorySftp(string home, IEnumerable<string>? folders = null, Dictionary<string, string>? files = null)
    {
        this.home = home;
        this.folders = [.. folders ?? [], home, "/"];
        this.files = (files ?? new()).ToDictionary(pair => pair.Key, pair => System.Text.Encoding.UTF8.GetBytes(pair.Value));
    }

    public string? Content(string path) { lock (gate) return files.TryGetValue(path, out var data) ? System.Text.Encoding.UTF8.GetString(data) : null; }
    public bool IsFolder(string path) { lock (gate) return folders.Contains(path); }

    static RemoteEntry Entry(string path, RemoteEntryKind kind, ulong? size = null) =>
        new(path.Split('/').Last(), path, kind, size, Convert.ToUInt32("644", 8), 1_700_000_000, false);

    public Task<string> Canonicalize(string path) => Task.FromResult(home);

    public Task<RemoteEntry[]> List(string path)
    {
        lock (gate)
        {
            if (!folders.Contains(path)) return Task.FromException<RemoteEntry[]>(new CoreException.Ssh("no such folder"));
            var dirs = folders.Where(f => f != path && RemotePath.Parent(f) == path).Select(f => Entry(f, RemoteEntryKind.Directory));
            var plain = files.Where(f => RemotePath.Parent(f.Key) == path).Select(f => Entry(f.Key, RemoteEntryKind.File, (ulong)f.Value.Length));
            return Task.FromResult(dirs.Concat(plain).ToArray());
        }
    }

    public Task<RemoteEntry> Stat(string path)
    {
        lock (gate)
        {
            if (folders.Contains(path)) return Task.FromResult(Entry(path, RemoteEntryKind.Directory));
            if (files.TryGetValue(path, out var data)) return Task.FromResult(Entry(path, RemoteEntryKind.File, (ulong)data.Length));
            return Task.FromException<RemoteEntry>(new CoreException.Ssh("no such file"));
        }
    }

    public Task Mkdir(string path)
    {
        lock (gate)
        {
            if (!folders.Contains(RemotePath.Parent(path))) return Task.FromException(new CoreException.Ssh("no parent"));
            if (folders.Contains(path) || files.ContainsKey(path)) return Task.FromException(new CoreException.Ssh("exists"));
            folders.Add(path);
        }
        return Task.CompletedTask;
    }

    public Task Rename(string from, string to)
    {
        lock (gate)
        {
            if (files.Remove(from, out var data)) files[to] = data;
            else if (folders.Remove(from)) folders.Add(to);
            else return Task.FromException(new CoreException.Ssh("no such file"));
        }
        return Task.CompletedTask;
    }

    public Task Delete(string path)
    {
        lock (gate)
        {
            Deleted.Add(path);
            if (folders.Contains(path) && (folders.Any(f => RemotePath.Parent(f) == path && f != path) || files.Keys.Any(f => RemotePath.Parent(f) == path)))
                return Task.FromException(new CoreException.Ssh("folder not empty"));
            files.Remove(path);
            folders.Remove(path);
        }
        return Task.CompletedTask;
    }

    public List<(string Path, uint Mode)> Chmods { get; } = [];
    public Task Chmod(string path, uint mode) { lock (gate) Chmods.Add((path, mode)); return Task.CompletedTask; }
    public Task Close() { Closed = true; return Task.CompletedTask; }

    public async Task<ulong> Download(string remotePath, string localPath, TransferDelegate? @delegate, CancelHandle? cancel)
    {
        if (DownloadError is { } error) throw error;
        byte[]? data;
        lock (gate) files.TryGetValue(remotePath, out data);
        if (data is null) throw new CoreException.Ssh("no such file");
        await System.IO.File.WriteAllBytesAsync(localPath, data);
        lock (gate) StagedAt.Add(localPath);
        @delegate?.OnProgress((ulong)data.Length, (ulong)data.Length);
        if (DuringDownload is { } during) await during();
        return (ulong)data.Length;
    }

    public async Task<ulong> Upload(string localPath, string remotePath, TransferDelegate? @delegate, CancelHandle? cancel)
    {
        var now = Interlocked.Increment(ref Running);
        lock (gate) MostAtOnce = Math.Max(MostAtOnce, now);
        try
        {
            if (Gate is { } gateTask) await gateTask.Task;
            var data = await System.IO.File.ReadAllBytesAsync(localPath);
            lock (gate)
            {
                if (!folders.Contains(RemotePath.Parent(remotePath))) throw new CoreException.Ssh("no parent");
                files[remotePath] = data;
                Uploads.Add(remotePath);
            }
            return (ulong)data.Length;
        }
        finally
        {
            Interlocked.Decrement(ref Running);
        }
    }
}

/// Opens hosts from a table of fake sessions.
sealed class FakeConnector(Dictionary<string, ISftpSession> hosts) : ISftpConnector
{
    public List<string> Opened { get; } = [];

    public Task<IFileSource> OpenAsync(string hostId, CancellationToken cancel)
    {
        Opened.Add(hostId);
        if (!hosts.TryGetValue(hostId, out var session)) return Task.FromException<IFileSource>(new CoreException.NotFound());
        return Task.FromResult<IFileSource>(new RemoteFileSource(hostId, session));
    }
}
