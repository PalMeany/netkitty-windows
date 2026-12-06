using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Sftp;

/// A host's files, through the core's SFTP session. Paths are POSIX. Names come from the
/// server and are untrusted: an entry with an unsafe name has no path, and nothing here
/// ever sends an empty path to the server.
public sealed class RemoteFileSource : IFileSource
{
    public FileSourceKind Kind => FileSourceKind.Remote;
    public PathStyle Style => PathStyle.Posix;
    public string SystemId => "host:" + HostId;
    public bool SupportsPermissions => true;

    public string HostId { get; }
    public ISftpSession Session { get; }
    readonly Func<Task>? onClose;
    int closed;

    /// `onClose` runs once after the session closes: it ends or releases the connection.
    public RemoteFileSource(string hostId, ISftpSession session, Func<Task>? onClose = null)
    {
        HostId = hostId;
        Session = session;
        this.onClose = onClose;
    }

    public Task<string> HomeAsync(CancellationToken cancel = default) => Session.Canonicalize(".");

    public async Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken cancel = default)
    {
        RequirePath(path);
        return Clean(await Session.List(path));
    }

    /// Without `.` and `..`. A server can list a path twice, and a row has one identity.
    public static IReadOnlyList<FileEntry> Clean(IEnumerable<RemoteEntry> listed)
    {
        var seen = new HashSet<string>();
        var result = new List<FileEntry>();
        foreach (var raw in listed)
        {
            if (raw.Name is "." or "..") continue;
            var entry = FileEntry.FromRemote(raw);
            if (seen.Add(entry.RowId)) result.Add(entry);
        }
        return result;
    }

    public async Task<FileEntry?> StatAsync(string path, CancellationToken cancel = default)
    {
        RequirePath(path);
        try
        {
            return FileEntry.FromRemote(await Session.Stat(path));
        }
        catch (CoreException error) when (!SftpErrors.IsUserChoice(error))
        {
            return null;
        }
    }

    public Task CreateFolderAsync(string path)
    {
        RequirePath(path);
        return Session.Mkdir(path);
    }

    public Task RenameAsync(string from, string to)
    {
        RequirePath(from);
        RequirePath(to);
        return Session.Rename(from, to);
    }

    public Task DeleteAsync(FileEntry entry)
    {
        if (entry.UnsafeName || entry.IsParent) return Task.CompletedTask;
        RequirePath(entry.Path);
        return Session.Delete(entry.Path);
    }

    public Task SetPermissionsAsync(string path, uint mode)
    {
        RequirePath(path);
        return Session.Chmod(path, mode & 0xFFF);
    }

    public Task<ulong> ReadToLocalAsync(string path, string localPath, TransferProgress? progress, CancellationToken cancel)
    {
        RequirePath(path);
        return WithCancel(cancel, handle => Session.Download(path, localPath, Bridge(progress), handle));
    }

    public Task<ulong> WriteFromLocalAsync(string localPath, string path, TransferProgress? progress, CancellationToken cancel)
    {
        RequirePath(path);
        return WithCancel(cancel, handle => Session.Upload(localPath, path, Bridge(progress), handle));
    }

    public async Task CloseAsync()
    {
        if (Interlocked.Exchange(ref closed, 1) == 1) return;
        try { await Session.Close(); }
        catch (Exception) { /* a session that is gone already is closed */ }
        if (onClose is not null)
        {
            try { await onClose(); }
            catch (Exception) { }
        }
    }

    static void RequirePath(string path)
    {
        if (string.IsNullOrEmpty(path)) throw new ArgumentException("An empty path never goes to the server.", nameof(path));
    }

    /// Runs a core call with a fresh handle that the token cancels: a handle stays
    /// cancelled once it is, so each call takes its own.
    public static async Task<T> WithCancel<T>(CancellationToken cancel, Func<CancelHandle, Task<T>> body)
    {
        if (cancel.IsCancellationRequested) throw new CoreException.Cancelled();
        using var handle = new CancelHandle();
        using (cancel.Register(handle.Cancel))
        {
            return await body(handle);
        }
    }

    static TransferDelegate? Bridge(TransferProgress? progress) => progress is null ? null : new ProgressDelegate(progress);

    /// Progress from a core thread. Nothing thrown here may reach the core.
    sealed class ProgressDelegate(TransferProgress progress) : TransferDelegate
    {
        public void OnProgress(ulong doneBytes, ulong? totalBytes)
        {
            try { progress(doneBytes, totalBytes); }
            catch (Exception) { }
        }
    }
}
