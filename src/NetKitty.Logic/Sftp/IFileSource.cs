namespace NetKitty.Logic.Sftp;

public enum FileSourceKind { Local, Remote }

/// Bytes done so far, and the total when it is known. Called on any thread.
public delegate void TransferProgress(ulong done, ulong? total);

/// What a pane browses: this PC, or a host over SFTP. Both panes and every transfer go
/// through this, so that Local↔Remote, Remote↔Remote and Local↔Local are the same code.
/// Every call may be slow (a stalled network drive, a far host), so each one is async and
/// none of them runs on the caller's thread for long.
public interface IFileSource
{
    FileSourceKind Kind { get; }
    PathStyle Style { get; }
    /// Two sources with the same id see the same files: `local`, or `host:<id>`.
    string SystemId { get; }
    /// Whether Permissions… means anything here. Windows files have no mode bits.
    bool SupportsPermissions { get; }

    /// Where a pane starts.
    Task<string> HomeAsync(CancellationToken cancel = default);
    /// What is in a folder, without `.` and `..`, each path listed once.
    Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken cancel = default);
    /// The entry at a path, following a link, or null if there is nothing there.
    Task<FileEntry?> StatAsync(string path, CancellationToken cancel = default);
    Task CreateFolderAsync(string path);
    Task RenameAsync(string from, string to);
    /// A remote file or empty folder goes for good; a local one goes to the Recycle Bin.
    Task DeleteAsync(FileEntry entry);
    Task SetPermissionsAsync(string path, uint mode);

    /// Copies the file at `path` to `localPath` on this PC. A failed or cancelled copy
    /// leaves no partial file. Returns the bytes copied.
    Task<ulong> ReadToLocalAsync(string path, string localPath, TransferProgress? progress, CancellationToken cancel);
    /// Copies `localPath` on this PC to `path` here, with the same promise.
    Task<ulong> WriteFromLocalAsync(string localPath, string path, TransferProgress? progress, CancellationToken cancel);

    Task CloseAsync();
}
