using System.Runtime.InteropServices;

namespace NetKitty.Logic.Sftp;

/// This PC, through System.IO. On Windows the top is This PC, which lists the drives.
/// Every call reads the disk on the thread pool: on the Mac a folder read at launch once
/// froze the app, and a stalled network drive must hold up only its pane.
public sealed class LocalFileSource : IFileSource
{
    public FileSourceKind Kind => FileSourceKind.Local;
    public PathStyle Style { get; }
    public string SystemId => "local";
    public bool SupportsPermissions => false;

    readonly string home;
    readonly Func<IReadOnlyList<FileEntry>> drives;

    /// Puts a file or folder in the Recycle Bin. Windows uses the shell; elsewhere, as in
    /// the tests, the default deletes outright.
    public Action<string, bool>? Recycle { get; init; }

    /// `home` is where a pane starts; `drives` lists This PC, for tests.
    public LocalFileSource(string? home = null, PathStyle? style = null, Func<IReadOnlyList<FileEntry>>? drives = null)
    {
        Style = style ?? FilePaths.Native;
        this.home = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        this.drives = drives ?? SystemDrives;
        if (OperatingSystem.IsWindows()) Recycle = ShellRecycle;
    }

    public Task<string> HomeAsync(CancellationToken cancel = default) => Task.FromResult(home);

    public Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken cancel = default) =>
        Task.Run(() =>
        {
            if (Style == PathStyle.Windows && FilePaths.IsTop(path, Style)) return drives();
            return Read(path, Style);
        }, cancel);

    public Task<FileEntry?> StatAsync(string path, CancellationToken cancel = default) =>
        Task.Run(() =>
        {
            if (Directory.Exists(path)) return Entry(new DirectoryInfo(path), Style) with { Kind = FileEntryKind.Directory };
            return File.Exists(path) ? Entry(new FileInfo(path), Style) : null;
        }, cancel);

    /// The folder's entries. A file the user may not read is left out rather than failing
    /// the whole folder, as Explorer does.
    public static IReadOnlyList<FileEntry> Read(string folder, PathStyle style)
    {
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = 0,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false,
        };
        var directory = new DirectoryInfo(folder);
        if (!directory.Exists) throw new DirectoryNotFoundException($"“{folder}” is not there any more.");
        return directory.EnumerateFileSystemInfos("*", options).Select(info => Entry(info, style)).ToList();
    }

    static FileEntry Entry(FileSystemInfo info, PathStyle style)
    {
        var attributes = info.Attributes;
        var isDirectory = attributes.HasFlag(FileAttributes.Directory);
        var isLink = attributes.HasFlag(FileAttributes.ReparsePoint) && info.LinkTarget is not null;
        uint? mode = null;
        if (!OperatingSystem.IsWindows())
        {
            try { mode = (uint)info.UnixFileMode & 0x1FF; } catch (IOException) { }
        }
        return new FileEntry
        {
            Name = info.Name,
            Path = info.FullName,
            Kind = isLink ? FileEntryKind.Symlink : isDirectory ? FileEntryKind.Directory : FileEntryKind.File,
            LinksToDirectory = isLink && isDirectory,
            Size = info is FileInfo file && !isLink ? file.Length : null,
            Modified = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
            Permissions = mode,
            IsHidden = attributes.HasFlag(FileAttributes.Hidden) || FileListing.IsDotfile(info.Name),
        };
    }

    /// The drives under This PC, as Explorer names them: `Windows (C:)`, `Local Disk (D:)`.
    /// A drive that isn't ready (an empty card reader, a lost network share) still shows.
    static IReadOnlyList<FileEntry> SystemDrives()
    {
        var result = new List<FileEntry>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            var letter = drive.Name.TrimEnd('\\', '/');
            string? label = null;
            long? size = null;
            try
            {
                if (drive.IsReady)
                {
                    label = drive.VolumeLabel;
                    size = drive.TotalSize;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            var kind = drive.DriveType switch
            {
                DriveType.Removable => "Removable Disk",
                DriveType.Network => "Network Drive",
                DriveType.CDRom => "CD Drive",
                DriveType.Ram => "RAM Disk",
                _ => "Local Disk",
            };
            result.Add(new FileEntry
            {
                Name = $"{(string.IsNullOrWhiteSpace(label) ? kind : label)} ({letter})",
                Path = drive.Name,
                Kind = FileEntryKind.Drive,
                DriveKind = kind,
                Size = size,
            });
        }
        return result;
    }

    public Task CreateFolderAsync(string path) => Task.Run(() =>
    {
        if (Directory.Exists(path) || File.Exists(path))
            throw new IOException($"Something called “{System.IO.Path.GetFileName(path)}” is already here.");
        Directory.CreateDirectory(path);
    });

    public Task RenameAsync(string from, string to) => Task.Run(() =>
    {
        // Only a change of case may land on the same name, as Windows names ignore case.
        var caseOnly = FilePaths.StringsEqual(from, to, Style) && from != to;
        if (!caseOnly && (Directory.Exists(to) || File.Exists(to)))
            throw new IOException($"Something called “{System.IO.Path.GetFileName(to)}” is already here.");
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to);
    });

    public Task DeleteAsync(FileEntry entry) => Task.Run(() =>
    {
        if (entry.IsParent || entry.Kind == FileEntryKind.Drive || entry.Path.Length == 0) return;
        var isDirectory = entry.IsDirectory && !entry.IsLink;
        if (Recycle is { } recycle)
        {
            recycle(entry.Path, isDirectory);
            return;
        }
        if (isDirectory) Directory.Delete(entry.Path, true);
        else File.Delete(entry.Path);
    });

    public Task SetPermissionsAsync(string path, uint mode) =>
        Task.FromException(new NotSupportedException("Files on Windows have no permission bits to change here."));

    public Task<ulong> ReadToLocalAsync(string path, string localPath, TransferProgress? progress, CancellationToken cancel) =>
        CopyFileAsync(path, localPath, progress, cancel);

    public Task<ulong> WriteFromLocalAsync(string localPath, string path, TransferProgress? progress, CancellationToken cancel) =>
        CopyFileAsync(localPath, path, progress, cancel);

    public Task CloseAsync() => Task.CompletedTask;

    /// Copies through a temporary file beside the target, which takes the name only once
    /// every byte is there, so a failed or cancelled copy leaves nothing behind.
    public static Task<ulong> CopyFileAsync(string from, string to, TransferProgress? progress, CancellationToken cancel) =>
        Task.Run(async () =>
        {
            var folder = System.IO.Path.GetDirectoryName(to) ?? throw new IOException("There is no folder to copy into.");
            var partial = System.IO.Path.Combine(folder, $".netkitty-{Guid.NewGuid():N}.part");
            ulong done = 0;
            try
            {
                await using (var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, true))
                await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, true))
                {
                    var total = (ulong)input.Length;
                    progress?.Invoke(0, total);
                    var buffer = new byte[1 << 20];
                    int read;
                    while ((read = await input.ReadAsync(buffer, cancel)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), cancel);
                        done += (ulong)read;
                        progress?.Invoke(done, total);
                    }
                }
                File.Move(partial, to, true);
                try { File.SetLastWriteTimeUtc(to, File.GetLastWriteTimeUtc(from)); } catch (IOException) { }
                return done;
            }
            catch
            {
                try { File.Delete(partial); } catch (IOException) { }
                throw;
            }
        }, cancel);

    // The Recycle Bin, through the shell, with no dialog of its own: the pane has asked.

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShFileOpStruct
    {
        public IntPtr Hwnd;
        public uint Func;
        public string From;
        public string? To;
        public ushort Flags;
        public int AnyOperationsAborted;
        public IntPtr NameMappings;
        public string? ProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    static extern int SHFileOperation(ref ShFileOpStruct operation);

    const uint FoDelete = 3;
    const ushort FofSilent = 0x4, FofNoConfirmation = 0x10, FofAllowUndo = 0x40, FofNoErrorUi = 0x400;

    static void ShellRecycle(string path, bool isDirectory)
    {
        var operation = new ShFileOpStruct
        {
            Func = FoDelete,
            // A list of paths, each ended by a NUL, and the list by another.
            From = path + "\0",
            Flags = FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi,
        };
        var result = SHFileOperation(ref operation);
        if (result != 0 || operation.AnyOperationsAborted != 0)
            throw new IOException($"Windows could not move “{System.IO.Path.GetFileName(path)}” to the Recycle Bin (0x{result:X}).");
    }

    /// Where a name from a server may be written inside `folder`, or null when it must be
    /// refused. The name is checked first, then the path: a link or junction already
    /// sitting there could redirect the write, and the result must stay in the folder.
    public static string? LocalDestination(string name, string folder)
    {
        if (RemotePath.SafeLocalName(name) is not { } safe) return null;
        string root;
        try { root = System.IO.Path.GetFullPath(folder); }
        catch (Exception) { return null; }
        var target = System.IO.Path.Combine(root, safe);
        try
        {
            if (new FileInfo(target).LinkTarget is not null) return null;
            if ((File.Exists(target) || Directory.Exists(target))
                && File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint)) return null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        var full = System.IO.Path.GetFullPath(target);
        var separators = new[] { System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar };
        var parent = System.IO.Path.GetDirectoryName(full)?.TrimEnd(separators);
        if (parent is null || !FilePaths.StringsEqual(parent, root.TrimEnd(separators), FilePaths.Native)) return null;
        return full;
    }
}
