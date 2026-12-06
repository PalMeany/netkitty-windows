using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Sftp;

/// The pinned SFTP tab, as `SftpTabView` and the session manager's panes on the Mac: two
/// panes, each this PC or a host, one transfer queue, and whatever the user is asked while
/// a host connects. Owner: sftp. Other areas use `Title`.
public sealed partial class SftpTabModel : ObservableObject
{
    [ObservableProperty] private string title = "SFTP";

    public SftpPanes Panes { get; }
    public TransferQueue Transfers { get; }
    public FileCopier Copier { get; }
    public SftpPrompts Prompts { get; }
    /// Every host in the vault, for the pane menus and the picker.
    public IReadOnlyList<HostRecord> Hosts { get; }

    readonly Func<SftpTabModel, ISftpConnector?> connector;
    readonly Func<LocalFileSource> makeLocalSource;

    /// A tab with no hosts, which shows only this PC. The app makes it with
    /// `AppModel.Sftp` instead.
    public SftpTabModel() : this(new ObservableCollection<HostRecord>(), _ => null) { }

    /// `hosts` is the vault's live list; `connector` opens a host, or is null while there is
    /// no core. `localSource` makes each local pane's source, for tests.
    public SftpTabModel(
        IReadOnlyList<HostRecord> hosts, Func<SftpTabModel, ISftpConnector?> connector,
        Func<LocalFileSource>? localSource = null, UiDispatcher? ui = null)
    {
        ui ??= new UiDispatcher();
        Hosts = hosts;
        this.connector = connector;
        makeLocalSource = localSource ?? (() => new LocalFileSource());
        Transfers = new TransferQueue(ui);
        Copier = new FileCopier(Transfers);
        Prompts = new SftpPrompts(ui);
        Panes = new SftpPanes(new FilePaneModel(makeLocalSource()), () => new FilePaneModel(makeLocalSource()), MakeRemote);
        Panes.Closing += pane =>
        {
            if (pane.Files is { } files) Transfers.CancelUsing(files);
        };
    }

    FilePaneModel? MakeRemote(string hostId)
    {
        if (connector(this) is not { } open) return null;
        return new FilePaneModel(hostId, HostTitle(hostId), cancel => open.OpenAsync(hostId, cancel));
    }

    public string HostTitle(string hostId) =>
        Hosts.FirstOrDefault(host => host.Id == hostId)?.Label is { Length: > 0 } label ? label : "Host";

    /// The hosts the picker lists for a search: label, address or tag, case aside, A to Z.
    public IReadOnlyList<HostRecord> HostsMatching(string search)
    {
        var needle = search.Trim();
        var matches = Hosts.Where(host => host.Id is not null && (needle.Length == 0
            || host.Label.Contains(needle, StringComparison.CurrentCultureIgnoreCase)
            || host.Address.Contains(needle, StringComparison.CurrentCultureIgnoreCase)
            || host.Tags.Any(tag => tag.Contains(needle, StringComparison.CurrentCultureIgnoreCase))));
        var names = FileListing.NameComparer;
        return matches.OrderBy(host => host.Label, names).ToList();
    }

    /// Puts this PC, a host, or the picker (null) in a pane, and starts what is new there.
    public async Task ShowAsync(PaneSource? source, PaneSide side)
    {
        var pane = Panes.Show(source, side) ?? Panes[side];
        if (pane is not null && !pane.HasStarted) await pane.StartAsync();
    }

    /// The first look at the tab: lists the panes it starts with.
    public async Task StartAsync()
    {
        foreach (var pane in Panes.Showing.ToList())
            if (!pane.HasStarted) await pane.StartAsync();
    }

    /// Closes every host, as when the vault locks.
    public void CloseRemotes()
    {
        Prompts.CancelPending();
        Panes.CloseRemotes();
    }

    // Transfers

    /// Names in `target`'s folder that these would replace, for the Replace question.
    public async Task<IReadOnlyList<string>> CollisionsAsync(FilePaneModel target, IEnumerable<string> names)
    {
        if (target.Files is null || !target.IsReady) return [];
        return RemoteCopy.Collisions(names, await ExistingNames(target.Files, target.Path), target.Style);
    }

    /// Names in a folder on this PC that these would replace, for Download….
    public async Task<IReadOnlyList<string>> CollisionsInLocalFolderAsync(string folder, IEnumerable<string> names)
    {
        var local = makeLocalSource();
        return RemoteCopy.Collisions(names, await ExistingNames(local, folder), local.Style);
    }

    static async Task<IReadOnlyList<string>> ExistingNames(IFileSource source, string folder)
    {
        try
        {
            return (await source.ListAsync(folder)).Select(entry => entry.Name).ToList();
        }
        catch (Exception error) when (!SftpErrors.IsUserChoice(error))
        {
            return [];
        }
    }

    /// Copies entries of one pane into the folder another shows: upload, download, or a
    /// copy between hosts, depending on what the two are.
    public async Task<CopyResult> SendAsync(
        FilePaneModel from, IReadOnlyList<FileEntry> entries, FilePaneModel to, ConflictChoice choice = ConflictChoice.Replace)
    {
        if (from.Files is not { } source || to.Files is not { } target || !to.IsReady) return new CopyResult([], []);
        var folder = to.Path;
        var existing = await ExistingNames(target, folder);
        var result = await Copier.CopyAsync(source, entries.Where(entry => !entry.UnsafeName).ToList(), target, folder, existing, choice);
        Report(to, result);
        await RefreshShowing(target.SystemId, folder);
        return result;
    }

    /// Files from Explorer, dropped on a pane or picked with Upload…, copied into the
    /// folder it shows.
    public async Task<CopyResult> ImportAsync(IReadOnlyList<string> localPaths, FilePaneModel to, ConflictChoice choice = ConflictChoice.Replace)
    {
        if (to.Files is not { } target || !to.IsReady) return new CopyResult([], []);
        var local = makeLocalSource();
        var entries = new List<FileEntry>();
        foreach (var path in localPaths)
            if (await local.StatAsync(path) is { } entry) entries.Add(entry with { Name = LocalName(path) });
        var folder = to.Path;
        var result = await Copier.CopyAsync(local, entries, target, folder, await ExistingNames(target, folder), choice);
        Report(to, result);
        await RefreshShowing(target.SystemId, folder);
        return result;
    }

    /// Entries of a pane saved into a folder on this PC, picked with Download….
    public async Task<CopyResult> DownloadAsync(
        FilePaneModel from, IReadOnlyList<FileEntry> entries, string localFolder, ConflictChoice choice = ConflictChoice.Replace)
    {
        if (from.Files is not { } source) return new CopyResult([], []);
        var local = makeLocalSource();
        var result = await Copier.CopyAsync(source, entries.Where(entry => !entry.UnsafeName).ToList(), local, localFolder,
            await ExistingNames(local, localFolder), choice);
        Report(from, result);
        await RefreshShowing(local.SystemId, localFolder);
        return result;
    }

    /// The last component of a local path, as a name to copy under.
    public static string LocalName(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        var cut = trimmed.LastIndexOfAny(['\\', '/']);
        return cut < 0 ? trimmed : trimmed[(cut + 1)..];
    }

    /// The rows a drag inside the app named, looked up again in the pane it came from.
    public (FilePaneModel Pane, IReadOnlyList<FileEntry> Entries)? ResolveDrag(SftpDragPayload payload)
    {
        if (Panes.Pane(payload.Pane) is not { } pane) return null;
        var entries = pane.EntriesWithIds(payload.Rows);
        return entries.Count == 0 ? null : (pane, entries);
    }

    /// The label of Send for a pane: where its selection would go.
    public string SendTitle(FilePaneModel from)
    {
        if (Panes.Across(from) is not { } to) return "Copy to Other Pane";
        if (from.IsLocal && !to.IsLocal) return "Upload to “" + to.Title + "”";
        if (!from.IsLocal && to.IsLocal) return "Download to Local";
        if (from.Source == to.Source) return "Copy to Other Pane";
        return "Copy to “" + to.Title + "”";
    }

    static void Report(FilePaneModel pane, CopyResult result)
    {
        if (result.Message is { } message) pane.ErrorMessage = message;
    }

    /// Two panes may be looking at the same folder of the same system.
    async Task RefreshShowing(string systemId, string folder)
    {
        foreach (var pane in Panes.Showing.ToList())
        {
            if (pane.Files?.SystemId == systemId && FilePaths.StringsEqual(pane.Path, folder, pane.Style))
                await pane.RefreshAsync();
        }
    }
}
