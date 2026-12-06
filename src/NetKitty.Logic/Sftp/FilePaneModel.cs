using CommunityToolkit.Mvvm.ComponentModel;

namespace NetKitty.Logic.Sftp;

/// What a pane can show, as Termius offers it: this PC, or any host.
public sealed record PaneSource(string? HostId)
{
    public static readonly PaneSource Local = new((string?)null);
    public static PaneSource Host(string hostId) => new(hostId);
    public bool IsLocal => HostId is null;
}

public enum PanePhase { Connecting, Ready, Failed, Closed }

/// One pane of the SFTP tab: a folder on this PC or on a host, as `LocalBrowserModel` and
/// `SftpBrowserModel` on the Mac, behind one `IFileSource`. Nothing is read until
/// `StartAsync`, and every read happens off the UI thread; a read that a newer one has
/// overtaken is dropped.
public sealed partial class FilePaneModel : ObservableObject
{
    public Guid Id { get; } = Guid.NewGuid();
    public PaneSource Source { get; }
    /// "Local", or the host's label.
    public string Title { get; }
    public bool IsLocal => Source.IsLocal;

    /// Opens the host's files; null for a local pane.
    readonly Func<CancellationToken, Task<IFileSource>>? connect;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Style), nameof(SupportsPermissions))]
    private IFileSource? files;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReady), nameof(IsConnecting), nameof(IsFailed), nameof(IsClosed))]
    private PanePhase phase;

    /// Why connecting failed, for the pane's failure view.
    [ObservableProperty] private string? failure;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoUp), nameof(VisibleCrumbs))]
    private string path = "";
    /// The folder as listed, before sorting and filtering.
    [ObservableProperty] private IReadOnlyList<FileEntry> entries = [];
    /// What the table shows: `..`, then the folder sorted and filtered.
    [ObservableProperty] private IReadOnlyList<FileEntry> rows = [];
    [ObservableProperty] private FileSort sort = new();
    [ObservableProperty] private string filter = "";
    [ObservableProperty] private bool showsHidden;
    [ObservableProperty] private bool isLoading;
    /// Something that went wrong, for an alert. The view clears it once shown.
    [ObservableProperty] private string? errorMessage;
    [ObservableProperty] private bool canGoBack;
    [ObservableProperty] private bool canGoForward;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsNoMatches), nameof(NoMatchesTitle), nameof(NoMatchesMessage))]
    private FilterResult filterState = FilterResult.ShowingAll;

    public NavigationHistory History { get; } = new();

    /// The rows the view has selected, `..` and unsafe names left out.
    public IReadOnlyList<FileEntry> Selection
    {
        get => selection;
        set
        {
            selection = value.Where(entry => !entry.IsParent && !entry.UnsafeName).ToList();
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(HasSingleSelection));
        }
    }
    IReadOnlyList<FileEntry> selection = [];
    public bool HasSelection => selection.Count > 0;
    public bool HasSingleSelection => selection.Count == 1;

    public PathStyle Style => Files?.Style ?? (IsLocal ? FilePaths.Native : PathStyle.Posix);
    public bool SupportsPermissions => Files?.SupportsPermissions ?? false;
    public bool IsReady => Phase == PanePhase.Ready;
    public bool IsConnecting => Phase == PanePhase.Connecting;
    public bool IsFailed => Phase == PanePhase.Failed;
    public bool IsClosed => Phase == PanePhase.Closed;
    public bool CanGoUp => hasLoaded && !FilePaths.IsTop(Path, Style);
    public bool HasStarted { get; private set; }

    public bool ShowsNoMatches => FilterState is FilterResult.NoMatches;
    public string NoMatchesTitle => FileListing.NoMatchesTitle(Filter);
    public string NoMatchesMessage => FilterState is FilterResult.NoMatches no ? FileListing.NoMatchesMessage(no.Hidden) : "";

    /// The path bar. On a host, as in Termius, no `/` once inside a folder. On Windows the
    /// bar starts at This PC, which is how the drives are reached.
    public IReadOnlyList<Crumb> VisibleCrumbs
    {
        get
        {
            if (!hasLoaded) return Style == PathStyle.Posix ? [new Crumb("/", "/")] : [];
            var all = FilePaths.Crumbs(Path, Style);
            return Style == PathStyle.Posix && all.Count > 1 ? all.Skip(1).ToList() : all;
        }
    }

    bool hasLoaded;
    int generation;
    int attempt;
    CancellationTokenSource? opening;

    /// A pane on this PC.
    public FilePaneModel(IFileSource local, string title = "Local")
    {
        Source = PaneSource.Local;
        Title = title;
        files = local;
        phase = PanePhase.Ready;
    }

    /// A pane on a host, which connects in `StartAsync`.
    public FilePaneModel(string hostId, string title, Func<CancellationToken, Task<IFileSource>> connect)
    {
        Source = PaneSource.Host(hostId);
        Title = title;
        this.connect = connect;
        phase = PanePhase.Connecting;
    }

    partial void OnEntriesChanged(IReadOnlyList<FileEntry> value) => Rebuild();
    partial void OnSortChanged(FileSort value) => Rebuild();
    partial void OnFilterChanged(string value) => Rebuild();
    partial void OnShowsHiddenChanged(bool value) => Rebuild();

    void Rebuild()
    {
        var shown = FileListing.Visible(Entries, Filter, ShowsHidden, entry => entry.Name, entry => entry.IsHidden);
        var sorted = FileListing.Sorted(shown, Sort, entry => entry.Row);
        if (CanGoUp) sorted.Insert(0, FileEntry.ParentRow(FilePaths.Parent(Path, Style)));
        Rows = sorted;
        FilterState = FileListing.Filter(Entries, Filter, ShowsHidden, entry => entry.Name, entry => entry.IsHidden);
        OnPropertyChanged(nameof(NoMatchesTitle));
    }

    /// The first look at the pane: connects to the host if there is one, then lists home.
    /// Nothing is read before this, so making the tab costs nothing.
    public async Task StartAsync()
    {
        HasStarted = true;
        if (connect is null)
        {
            if (hasLoaded || Files is null) return;
            try
            {
                await NavigateAsync(await Files.HomeAsync());
            }
            catch (Exception error)
            {
                ErrorMessage = SftpErrors.Message(error);
            }
            return;
        }
        var current = ++attempt;
        opening?.Cancel();
        var cancel = new CancellationTokenSource();
        opening = cancel;
        Phase = PanePhase.Connecting;
        Failure = null;
        try
        {
            var opened = await connect(cancel.Token);
            if (current != attempt)
            {
                await opened.CloseAsync();
                return;
            }
            Files = opened;
            var home = await opened.HomeAsync();
            if (current != attempt) return;
            Phase = PanePhase.Ready;
            hasLoaded = false;
            History.Clear();
            await NavigateAsync(home);
        }
        catch (Exception error)
        {
            if (current != attempt) return;
            Phase = SftpErrors.IsUserChoice(error) ? PanePhase.Closed : PanePhase.Failed;
            Failure = SftpErrors.IsUserChoice(error) ? null : SftpErrors.Message(error);
        }
        finally
        {
            if (opening == cancel) opening = null;
            cancel.Dispose();
        }
    }

    /// Stops connecting. A connection that is up already stays up.
    public void CancelConnecting()
    {
        if (Phase != PanePhase.Connecting) return;
        if (opening is { } cancel)
        {
            cancel.Cancel();
        }
        else
        {
            attempt++;
            Phase = PanePhase.Closed;
        }
    }

    /// Closes a host pane. Its transfers are stopped by whoever owns the queue.
    public void Close()
    {
        if (IsLocal) return;
        attempt++;
        generation++;
        opening?.Cancel();
        var closing = Files;
        Files = null;
        Phase = PanePhase.Closed;
        IsLoading = false;
        if (closing is not null) _ = closing.CloseAsync();
    }

    // Navigation

    public Task NavigateAsync(string target) => LoadAsync(target, record: true);

    public Task RefreshAsync() => hasLoaded ? LoadAsync(Path, record: false) : Task.CompletedTask;

    public Task GoUpAsync() => CanGoUp ? NavigateAsync(FilePaths.Parent(Path, Style)) : Task.CompletedTask;

    public Task GoBackAsync() =>
        History.GoBack(Path) is { } previous ? LoadAsync(previous, record: false) : Task.CompletedTask;

    public Task GoForwardAsync() =>
        History.GoForward(Path) is { } next ? LoadAsync(next, record: false) : Task.CompletedTask;

    async Task LoadAsync(string target, bool record)
    {
        if (Files is not { } source) return;
        target = FilePaths.Normalize(target, source.Style);
        if (target.Length == 0 && source.Style == PathStyle.Posix) target = "/";
        var wanted = ++generation;
        IsLoading = true;
        try
        {
            var listed = await source.ListAsync(target);
            if (wanted != generation) return;
            var moved = !hasLoaded || !FilePaths.StringsEqual(target, Path, source.Style);
            if (record && hasLoaded) History.Visit(Path, target);
            hasLoaded = true;
            Path = target;
            // A filter is for the folder it was typed in.
            if (moved) Filter = "";
            var kept = selection.Select(entry => entry.RowId).ToHashSet();
            Entries = listed;
            Selection = moved ? [] : listed.Where(entry => kept.Contains(entry.RowId)).ToList();
        }
        catch (Exception error)
        {
            if (wanted != generation) return;
            if (!SftpErrors.IsUserChoice(error)) ErrorMessage = SftpErrors.Message(error);
        }
        finally
        {
            if (wanted == generation)
            {
                IsLoading = false;
                CanGoBack = History.CanGoBack;
                CanGoForward = History.CanGoForward;
                OnPropertyChanged(nameof(CanGoUp));
                OnPropertyChanged(nameof(VisibleCrumbs));
            }
        }
    }

    /// Opens a row: a folder, a drive, `..`, or a link that turns out to lead to a folder.
    /// Returns false for a file, which the view may open with its app on this PC.
    public async Task<bool> OpenAsync(FileEntry entry)
    {
        if (entry.IsParent)
        {
            await NavigateAsync(entry.Path);
            return true;
        }
        if (entry.UnsafeName || entry.Path.Length == 0 || Files is not { } source) return false;
        if (entry.IsDirectory || (entry.IsLink && entry.LinksToDirectory))
        {
            await NavigateAsync(entry.Path);
            return true;
        }
        if (entry.IsLink)
        {
            // A link may lead to a folder, and only following it can tell.
            if (await source.StatAsync(entry.Path) is { IsDirectory: true })
            {
                await NavigateAsync(entry.Path);
                return true;
            }
        }
        return false;
    }

    // Changes

    async Task Perform(Func<IFileSource, Task> action)
    {
        if (Files is not { } source) return;
        try
        {
            await action(source);
        }
        catch (Exception error)
        {
            if (!SftpErrors.IsUserChoice(error)) ErrorMessage = SftpErrors.Message(error);
        }
        await RefreshAsync();
    }

    /// Why this name can't be used here, for the name dialog; null when it can.
    public string? NameProblem(string name) => FileNames.Problem(name, Style);

    public Task CreateFolderAsync(string name)
    {
        if (NameProblem(name) is { } problem)
        {
            ErrorMessage = problem;
            return Task.CompletedTask;
        }
        var target = FilePaths.Join(Path, FileNames.Clean(name), Style);
        return Perform(source => source.CreateFolderAsync(target));
    }

    /// Renames in place. A name with a slash, or `.`/`..`, would land somewhere else.
    public Task RenameAsync(FileEntry entry, string name)
    {
        if (entry.UnsafeName || entry.IsParent || entry.Path.Length == 0 || entry.Kind == FileEntryKind.Drive)
            return Task.CompletedTask;
        if (NameProblem(name) is { } problem)
        {
            ErrorMessage = problem;
            return Task.CompletedTask;
        }
        var clean = FileNames.Clean(name);
        if (clean == entry.Name) return Task.CompletedTask;
        var target = FilePaths.Join(FilePaths.Parent(entry.Path, Style), clean, Style);
        return Perform(source => source.RenameAsync(entry.Path, target));
    }

    public Task DeleteAsync(IReadOnlyList<FileEntry> doomed) => Perform(async source =>
    {
        foreach (var entry in doomed)
        {
            if (entry.UnsafeName || entry.IsParent || entry.Path.Length == 0 || entry.Kind == FileEntryKind.Drive) continue;
            await source.DeleteAsync(entry);
        }
    });

    public Task SetPermissionsAsync(FileEntry entry, uint mode)
    {
        if (entry.UnsafeName || entry.IsParent || entry.Path.Length == 0 || !SupportsPermissions) return Task.CompletedTask;
        return Perform(source => source.SetPermissionsAsync(entry.Path, mode & 0x1FF));
    }

    /// The entries with these row ids, as a drag names them, from this pane's own listing.
    public IReadOnlyList<FileEntry> EntriesWithIds(IEnumerable<string> rowIds)
    {
        var wanted = rowIds.ToHashSet();
        return Entries.Where(entry => wanted.Contains(entry.RowId) && !entry.UnsafeName).ToList();
    }

    /// What the delete confirmation asks.
    public string DeleteQuestion(IReadOnlyList<FileEntry> doomed)
    {
        var what = doomed.Count == 1 ? $"“{doomed[0].DisplayName}”" : $"{doomed.Count} items";
        return IsLocal && OperatingSystem.IsWindows() ? $"Move {what} to the Recycle Bin?" : $"Delete {what}?";
    }

    public string DeleteDetail => IsLocal
        ? (OperatingSystem.IsWindows() ? "You can restore it from the Recycle Bin." : "This can’t be undone.")
        : "This can’t be undone. A folder has to be empty first.";
}
