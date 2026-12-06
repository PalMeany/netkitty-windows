namespace NetKitty.Logic.Sftp;

/// What a copy left out, as text safe to show, and what went wrong on the way.
public sealed record CopyResult(IReadOnlyList<string> Refused, IReadOnlyList<string> Errors)
{
    public bool IsClean => Refused.Count == 0 && Errors.Count == 0;

    /// One line for the pane's error, or null when all went.
    public string? Message =>
        Refused.Count > 0 ? "Skipped what can’t be copied: " + string.Join(", ", Refused)
        : Errors.Count > 0 ? string.Join("\n", Errors.Distinct())
        : null;
}

/// Copies files and folders from one source into a folder of another, whatever the two
/// are: this PC to a host is an upload, a host to this PC a download, and a host to a host
/// goes through a private folder on this PC, deleted as soon as each file has been sent.
/// Folders are walked here, made on the target as they come, and each file becomes one
/// item in the transfer queue.
public sealed class FileCopier(TransferQueue queue)
{
    /// A folder deeper than this is a server trying to run the PC out of disk or stack.
    public const int MaxTreeDepth = 64;

    /// Where files copied between hosts wait. Tests point it at their own folder.
    public string StagingRoot { get; set; } = Path.GetTempPath();

    public TransferQueue Queue => queue;

    /// Copies `entries` of `from` into `folder` of `to`. `existing` are the names already
    /// there, which `choice` settles. Waits until every file has gone, failed or been
    /// cancelled.
    public async Task<CopyResult> CopyAsync(
        IFileSource from, IReadOnlyList<FileEntry> entries, IFileSource to, string folder,
        IEnumerable<string> existing, ConflictChoice choice)
    {
        var run = new Run(this, from, to);
        var wanted = entries.Where(entry => !entry.IsParent && entry.Name is not "." and not "..").ToList();
        var names = RemoteCopy.Plan(wanted.Select(entry => entry.Name), existing, choice, to.Style);
        for (var i = 0; i < wanted.Count; i++)
        {
            if (names[i] is not { } name) continue;
            var entry = wanted[i];
            // Copying a file onto itself would only rewrite it.
            if (run.SameSystem && !entry.UnsafeName && entry.Path.Length > 0
                && FilePaths.StringsEqual(FilePaths.Join(folder, name, to.Style), entry.Path, to.Style)) continue;
            await run.Walk(entry, name, folder, 0);
        }
        await Task.WhenAll(run.Jobs);
        return new CopyResult(run.Refused, run.Errors);
    }

    sealed class Run(FileCopier copier, IFileSource from, IFileSource to)
    {
        public readonly List<Task> Jobs = [];
        public readonly List<string> Refused = [];
        public readonly List<string> Errors = [];
        public bool SameSystem => from.SystemId == to.SystemId;

        TransferDirection Direction =>
            from.Kind == FileSourceKind.Local && to.Kind == FileSourceKind.Remote ? TransferDirection.Upload
            : from.Kind == FileSourceKind.Remote && to.Kind == FileSourceKind.Local ? TransferDirection.Download
            : TransferDirection.Copy;

        /// A name from a server becomes a path on this PC or on another host, so it gets the
        /// checks a local name gets: one component, no `..`, nothing hidden, and on this PC
        /// nothing Windows reads specially.
        bool NameIsSafe(string name) => to.Kind == FileSourceKind.Local
            ? RemotePath.SafeLocalName(name) is not null
            : SafeRemoteName(name);

        static bool SafeRemoteName(string name) =>
            name.Length > 0 && name is not "." and not ".." && !name.Contains('/') && !name.Contains('\\')
            && !UntrustedText.ContainsHidden(name);

        void Refuse(FileEntry entry, string? why = null) =>
            Refused.Add(UntrustedText.Visible(entry.Name) + (why is null ? "" : $" ({why})"));

        public async Task Walk(FileEntry entry, string name, string folder, int depth)
        {
            // A link inside a local folder can lead back up it, so links there are not followed.
            if (depth > 0 && from.Kind == FileSourceKind.Local && entry.IsLink) return;
            // `Other` is a device or a pipe, and reading one may never end.
            if (depth >= MaxTreeDepth || entry.Kind is FileEntryKind.Other or FileEntryKind.Drive
                || entry.UnsafeName || entry.Path.Length == 0 || !NameIsSafe(name))
            {
                Refuse(entry);
                return;
            }
            string destination;
            if (to.Kind == FileSourceKind.Local)
            {
                if (LocalFileSource.LocalDestination(name, folder) is not { } local)
                {
                    Refuse(entry);
                    return;
                }
                destination = local;
            }
            else
            {
                destination = FilePaths.Join(folder, name, to.Style);
            }

            var isFolder = entry.IsDirectory || (entry.IsLink && entry.LinksToDirectory && from.Kind == FileSourceKind.Local);
            if (isFolder)
            {
                await WalkFolder(entry, destination, depth);
                return;
            }

            var item = new TransferItem(name, Direction, from, to);
            Jobs.Add(copier.Queue.Enqueue(item, (progress, cancel) => CopyFile(entry.Path, destination, item, progress, cancel)));
        }

        async Task WalkFolder(FileEntry entry, string destination, int depth)
        {
            if (SameSystem && FilePaths.IsSameOrInside(destination, entry.Path, to.Style))
            {
                Refuse(entry, "into itself");
                return;
            }
            try
            {
                if (await to.StatAsync(destination) is { } existing)
                {
                    // Merging into a folder that is already there is fine. A file is not.
                    if (!existing.IsDirectory)
                    {
                        Refuse(entry);
                        return;
                    }
                }
                else
                {
                    await to.CreateFolderAsync(destination);
                }
                var children = await from.ListAsync(entry.Path);
                foreach (var child in FileListing.Sorted(children, new FileSort(), row => row.Row))
                    await Walk(child, child.Name, destination, depth + 1);
            }
            catch (Exception error) when (!SftpErrors.IsUserChoice(error))
            {
                Errors.Add(SftpErrors.Message(error));
            }
        }

        async Task<ulong> CopyFile(string source, string destination, TransferItem item, TransferProgress progress, CancellationToken cancel)
        {
            if (from.Kind == FileSourceKind.Local) return await to.WriteFromLocalAsync(source, destination, progress, cancel);
            if (to.Kind == FileSourceKind.Local) return await from.ReadToLocalAsync(source, destination, progress, cancel);
            var staging = RemoteCopy.MakeStaging(copier.StagingRoot);
            try
            {
                var local = Path.Combine(staging, "file");
                await from.ReadToLocalAsync(source, local,
                    (done, total) => Report(progress, false, done, total), cancel);
                if (item.CancelRequested) throw new OperationCanceledException();
                return await to.WriteFromLocalAsync(local, destination,
                    (done, total) => Report(progress, true, done, total), cancel);
            }
            finally
            {
                try { Directory.Delete(staging, true); } catch (IOException) { }
            }
        }

        static void Report(TransferProgress progress, bool upload, ulong done, ulong? total)
        {
            var mapped = RemoteCopy.Progress(upload, done, total);
            progress(mapped.Done, mapped.Total);
        }
    }
}
