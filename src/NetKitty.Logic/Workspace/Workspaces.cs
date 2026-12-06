using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Logic.Terminal;

namespace NetKitty.Logic.Workspace;

/// A pane of a saved layout: which host it connects to, or `local` for a shell on this PC.
/// Nothing else is kept: no terminal contents, no credentials.
public sealed record WorkspacePane(string HostId)
{
    /// A local shell's host ID, as `TerminalSessionModel.localHostId` on the Mac.
    public const string LocalHostId = "local";
    /// What a quick connect's host ID starts with, as `ConnectionPool.directPrefix` on the Mac.
    public const string QuickConnectPrefix = "quick:";

    public string HostId { get; init; } = HostId ?? throw new ArgumentNullException(nameof(HostId));

    /// A quick connect is not a vault host, so there is nothing to connect to later.
    [JsonIgnore]
    public bool IsSavable => HostId.Length > 0 && !HostId.StartsWith(QuickConnectPrefix, StringComparison.Ordinal);
}

/// A named layout of hosts, saved with Ctrl+S (⌘S on the Mac) and opened from the palette.
/// `Workspace` on the Mac; renamed so it doesn't clash with this namespace.
public sealed record SavedWorkspace(Guid Id, string Name, SplitNode<WorkspacePane> Root, DateTimeOffset Created)
{
    public string Name { get; init; } = Name ?? throw new ArgumentNullException(nameof(Name));
    public SplitNode<WorkspacePane> Root { get; init; } = Root ?? throw new ArgumentNullException(nameof(Root));

    [JsonIgnore]
    public int PaneCount => Root.Count;

    /// What can open of a layout: the panes whose host is still in the vault, and local
    /// shells. A pane that goes gives its room to its neighbour. `Dropped` counts them.
    public static (SplitNode<WorkspacePane>? Root, int Dropped) Resolve(SplitNode<WorkspacePane> root, Func<string, bool> hostExists)
    {
        var kept = root.Keep(pane => pane.HostId == WorkspacePane.LocalHostId || hostExists(pane.HostId));
        return (kept, root.Count - (kept?.Count ?? 0));
    }

    /// The line a tab opened from a layout shows when panes were left out; null for none.
    public static string? DroppedNote(int dropped) => dropped switch
    {
        <= 0 => null,
        1 => "1 pane was left out: its host is no longer in the vault.",
        _ => $"{dropped} panes were left out: their hosts are no longer in the vault.",
    };
}

/// A session tab as Reopen keeps it between launches. `Focused` is the focused pane, by its
/// place in reading order.
public sealed record SavedTab(SplitNode<WorkspacePane> Root, string? Title = null, int Focused = 0)
{
    public SplitNode<WorkspacePane> Root { get; init; } = Root ?? throw new ArgumentNullException(nameof(Root));

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init; } = Title;

    /// A live tab's layout, with each pane's host. Panes `hostId` has nothing for, and quick
    /// connects, are left out; null if nothing is left. (The Mac also leaves out panes that
    /// watch someone else's session: return null for those.)
    public static SavedTab? FromLayout(string? title, PaneLayout layout, Func<Guid, string?> hostId)
    {
        var hosts = new Dictionary<Guid, WorkspacePane>();
        foreach (var pane in layout.Panes)
            if (hostId(pane) is { } host && new WorkspacePane(host) is { IsSavable: true } saved)
                hosts[pane] = saved;
        if (layout.Root.Keep(hosts.ContainsKey) is not { } tree) return null;
        var focused = 0;
        var leaves = tree.Leaves;
        for (var i = 0; i < leaves.Count; i++) if (leaves[i] == layout.Focused) { focused = i; break; }
        return new SavedTab(tree.Map(id => hosts[id]), title, focused);
    }

    /// The layout a tab opens on, as the Mac's `openSaved`: panes whose host left the vault
    /// are left out (`Dropped`, see SavedWorkspace.DroppedNote), and `makePane` makes each
    /// of the others, returning its pane ID or null when it can't. The saved focus holds
    /// only when nothing was dropped. Null when nothing is left: the caller closes the panes
    /// it made.
    public (PaneLayout? Layout, int Dropped) Restore(Func<string, bool> hostExists, Func<WorkspacePane, Guid?> makePane)
    {
        var (root, dropped) = SavedWorkspace.Resolve(Root, hostExists);
        if (root is null) return (null, dropped);
        // Panes are made in reading order; a leaf's place stands for it, as the same host
        // can be in several panes.
        var made = root.Leaves.Select(makePane).ToList();
        var place = 0;
        var tree = root.Map(_ => place++).Keep(i => made[i] is not null)?.Map(i => made[i]!.Value);
        if (tree is null) return (null, dropped);
        var leaves = tree.Leaves;
        Guid? focus = dropped == 0 && Focused >= 0 && Focused < leaves.Count ? leaves[Focused] : null;
        return (PaneLayout.FromTree(tree, focus), dropped);
    }
}

/// The session tabs open when the app last ran, and the one that was showing, if a session
/// tab was.
public sealed record OpenTabs(IReadOnlyList<SavedTab> Tabs, int? Selected = null)
{
    public IReadOnlyList<SavedTab> Tabs { get; init; } = Tabs ?? throw new ArgumentNullException(nameof(Tabs));

    /// What Reopen keeps of the strip: each session tab that has something to save, in
    /// order, and which of them is selected.
    public static OpenTabs Snapshot<TTab>(IEnumerable<TTab> tabs, Func<TTab, SavedTab?> saved, Func<TTab, bool> isSelected)
    {
        var kept = new List<SavedTab>();
        int? selected = null;
        foreach (var tab in tabs)
        {
            if (saved(tab) is not { } layout) continue;
            if (isSelected(tab)) selected = kept.Count;
            kept.Add(layout);
        }
        return new OpenTabs(kept, selected);
    }

    public bool Equals(OpenTabs? other) => other is not null && Selected == other.Selected && Tabs.SequenceEqual(other.Tabs);

    public override int GetHashCode() => HashCode.Combine(Tabs.Count, Selected);
}

/// Saved workspaces and the open tabs to reopen, as JSON files in the data folder. They
/// name hosts by vault ID and nothing more. Use it on the UI thread.
public sealed class WorkspaceStore : ObservableObject
{
    public const string ReopenTabsKey = "reopenTabsOnLaunch";
    public const string WorkspacesFile = "workspaces.json";
    public const string OpenTabsFile = "open-tabs.json";
    public const int MaxNameLength = 80;

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    readonly string directory;
    readonly IPreferenceStore preferences;

    IReadOnlyList<SavedWorkspace> workspaces;
    /// By name, then oldest first.
    public IReadOnlyList<SavedWorkspace> Workspaces
    {
        get => workspaces;
        private set => SetProperty(ref workspaces, value);
    }

    string? lastError;
    /// Why the last write failed, if it did.
    public string? LastError
    {
        get => lastError;
        private set => SetProperty(ref lastError, value);
    }

    bool reopenTabs;
    /// Reopen tabs on launch; on by default. Turning it off forgets the tabs recorded so far.
    public bool ReopenTabs
    {
        get => reopenTabs;
        set
        {
            SetProperty(ref reopenTabs, value);
            preferences.Set(ReopenTabsKey, value);
            if (!value) Remove(OpenTabsFile);
        }
    }

    /// `directory` is the data folder (%LOCALAPPDATA%\NetKitty).
    public WorkspaceStore(string directory, IPreferenceStore preferences)
    {
        this.directory = directory;
        this.preferences = preferences;
        reopenTabs = preferences.GetBool(ReopenTabsKey) ?? true;
        workspaces = Sorted(Read<WorkspacesDocument>(WorkspacesFile)?.Workspaces ?? []);
    }

    // Workspaces

    public SavedWorkspace? Find(Guid id) => workspaces.FirstOrDefault(w => w.Id == id);

    /// Saves a layout under a name. Quick connects are left out; null if nothing is left.
    public SavedWorkspace? Save(string name, SplitNode<WorkspacePane> root, DateTimeOffset? now = null)
    {
        if (root.Keep(pane => pane.IsSavable) is not { } kept) return null;
        var workspace = new SavedWorkspace(Guid.NewGuid(), Clean(name), kept, now ?? DateTimeOffset.UtcNow);
        Workspaces = Sorted([.. workspaces, workspace]);
        WriteWorkspaces();
        return workspace;
    }

    /// A blank name changes nothing.
    public void Rename(Guid id, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || Find(id) is not { } workspace) return;
        var renamed = workspace with { Name = Clean(name) };
        Workspaces = Sorted(workspaces.Select(w => w.Id == id ? renamed : w));
        WriteWorkspaces();
    }

    public void Delete(Guid id)
    {
        if (Find(id) is null) return;
        Workspaces = workspaces.Where(w => w.Id != id).ToList();
        WriteWorkspaces();
    }

    /// `base`, or `base 2`, `base 3`… so that a new workspace does not take an existing name
    /// (compared without case).
    public string SuggestedName(string @base)
    {
        @base = Clean(@base);
        var taken = workspaces.Select(w => w.Name.ToLowerInvariant()).ToHashSet();
        if (!taken.Contains(@base.ToLowerInvariant())) return @base;
        var number = 2;
        while (taken.Contains($"{@base} {number}".ToLowerInvariant())) number++;
        return $"{@base} {number}";
    }

    // Open tabs

    /// Keeps what is open for the next launch, while Reopen is on. No tabs, no file.
    public void RecordOpenTabs(OpenTabs tabs)
    {
        if (!reopenTabs) return;
        if (tabs.Tabs.Count == 0) { Remove(OpenTabsFile); return; }
        Write(new OpenTabsDocument(tabs.Tabs, tabs.Selected), OpenTabsFile);
    }

    /// The tabs to reopen, while Reopen is on.
    public OpenTabs? OpenTabsToRestore()
    {
        if (!reopenTabs || Read<OpenTabsDocument>(OpenTabsFile) is not { Tabs.Count: > 0 } file) return null;
        return new OpenTabs(file.Tabs, file.Selected);
    }

    /// The vault has left this PC: its hosts are gone, so are layouts of them.
    public void ForgetAll()
    {
        Workspaces = [];
        Remove(WorkspacesFile);
        Remove(OpenTabsFile);
    }

    // Files

    sealed record WorkspacesDocument(IReadOnlyList<SavedWorkspace> Workspaces, int Version = 1);

    sealed record OpenTabsDocument(IReadOnlyList<SavedTab> Tabs, int? Selected = null, int Version = 1)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Selected { get; init; } = Selected;
    }

    /// One line, trimmed, at most MaxNameLength characters; "Workspace" when blank.
    static string Clean(string name)
    {
        var line = string.Join(' ', name.Split(['\n', '\r', '\x0B', '\x0C', '\x85', '\x2028', '\x2029'])).Trim();
        if (line.Length == 0) return "Workspace";
        var text = new StringInfo(line);
        return text.LengthInTextElements > MaxNameLength ? text.SubstringByTextElements(0, MaxNameLength) : line;
    }

    /// As Finder sorts (`localizedStandardCompare`): without case, numbers by value.
    /// Numbers by value need ICU (or NLS); without them (invariant globalization), by text.
    static readonly CompareOptions NameOrder = NumericOrderingWorks()
        ? CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth | CompareOptions.NumericOrdering
        : CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth;

    static bool NumericOrderingWorks()
    {
        try
        {
            return CultureInfo.CurrentCulture.CompareInfo.Compare(
                "9", "10", CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth | CompareOptions.NumericOrdering) < 0;
        }
        catch (Exception) { return false; }
    }

    static int Order(SavedWorkspace a, SavedWorkspace b)
    {
        var byName = CultureInfo.CurrentCulture.CompareInfo.Compare(a.Name, b.Name, NameOrder);
        if (byName == 0) byName = string.CompareOrdinal(a.Name, b.Name);
        return byName != 0 ? byName : a.Created.CompareTo(b.Created);
    }

    static List<SavedWorkspace> Sorted(IEnumerable<SavedWorkspace> list)
    {
        var sorted = list.ToList();
        sorted.Sort(Order);
        return sorted;
    }

    void WriteWorkspaces()
    {
        if (workspaces.Count == 0) { Remove(WorkspacesFile); return; }
        Write(new WorkspacesDocument(workspaces), WorkspacesFile);
    }

    /// A file that can't be read counts as none; the next save replaces it.
    T? Read<T>(string name) where T : class
    {
        try
        {
            var path = Path.Combine(directory, name);
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : null;
        }
        catch (Exception) { return null; }
    }

    /// Written whole, then moved into place. On Unix only the user can read it (0600);
    /// %LOCALAPPDATA% is already the user's own on Windows.
    void Write<T>(T value, string name)
    {
        var path = Path.Combine(directory, name);
        var temporary = path + ".tmp";
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(directory);
                File.WriteAllText(temporary, JsonSerializer.Serialize(value, Json));
            }
            else
            {
                Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.Delete(temporary);
                using (var stream = new FileStream(temporary, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                }))
                    JsonSerializer.Serialize(stream, value, Json);
            }
            File.Move(temporary, path, true);
            LastError = null;
        }
        catch (Exception error)
        {
            try { File.Delete(temporary); } catch (Exception) { }
            LastError = $"NetKitty can’t save {name}: {error.Message}";
        }
    }

    void Remove(string name)
    {
        try { File.Delete(Path.Combine(directory, name)); } catch (Exception) { }
    }
}
