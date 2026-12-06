using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Workspace;

namespace NetKitty.Logic.Terminal;

/// One terminal tab: one pane, or several in nested splits, as `SessionTab` on the Mac. The
/// focused pane is what menus, the side panel and the tab's title act on. Use it from the UI
/// thread.
public sealed partial class TerminalTabModel : ObservableObject, NetKitty.Logic.Shell.ITabContent
{
    /// Room between panes, and the smallest a pane may get, as on the Mac.
    public const double PaneSpacing = 8;
    public static readonly LayoutSize MinimumPane = new(180, 110);

    public Guid Id { get; } = Guid.NewGuid();
    public ConnectionPool Pool { get; }

    PaneLayout layout;
    readonly Dictionary<Guid, TerminalSessionModel> panes = [];

    /// Every pane, left to right and top to bottom.
    public ObservableCollection<TerminalSessionModel> Panes { get; } = [];

    /// Set by Rename, or the workspace's name. Otherwise the tab shows the host's name.
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Title))] private string? customTitle;
    /// A line above the panes, such as which panes of a workspace could not open.
    [ObservableProperty] private string? note;
    /// Changes whenever the layout does, for views that redraw it.
    [ObservableProperty] private int layoutVersion;

    /// The size the panes were last drawn in, so that the arrows follow what is on screen.
    public LayoutSize PaneArea { get; set; } = LayoutSize.Unit;

    public TerminalTabModel(ConnectionPool pool, TerminalSessionModel first)
    {
        Pool = pool;
        layout = new PaneLayout(first.Id);
        Attach(first);
        Sync();
    }

    /// A tab made of panes that already exist, as a saved workspace opens.
    public TerminalTabModel(ConnectionPool pool, PaneLayout layout, IEnumerable<TerminalSessionModel> panes)
    {
        Pool = pool;
        this.layout = layout;
        foreach (var pane in panes) Attach(pane);
        Sync();
    }

    public PaneLayout Layout => layout;

    /// The focused pane.
    public TerminalSessionModel Focused => panes[layout.Focused];

    /// The host of the focused pane, as the scaffold's stub had it.
    public HostRecord? Host => Pool.Vault.Host(Focused.HostId);

    public string Title => panes.Count == 0 ? CustomTitle ?? "" : CustomTitle
        ?? (layout.IsSplit ? $"{Focused.HostLabel} +{layout.Panes.Count - 1}" : Focused.Title);

    public bool IsLive => panes.Values.Any(p => p.IsLive);

    /// Live panes: closing the tab asks first when there are any.
    public int LiveCount => panes.Values.Count(p => p.IsLive);

    /// What the tab strip shows next to the title.
    public NetKitty.Logic.Shell.TabStatus TabStatus =>
        panes.Count == 0 ? NetKitty.Logic.Shell.TabStatus.Ended
        : panes.Values.Any(p => p.IsConnecting && p.Failure is null) ? NetKitty.Logic.Shell.TabStatus.Connecting
        : Focused.Phase is SessionPhase.Failed or SessionPhase.Lost ? NetKitty.Logic.Shell.TabStatus.Failed
        : IsLive ? NetKitty.Logic.Shell.TabStatus.Connected
        : NetKitty.Logic.Shell.TabStatus.Ended;

    /// The tab left the strip: every pane ends.
    public void Close() => CloseAll();
    public bool IsConnecting => panes.Values.Any(p => p.IsConnecting);
    public bool HasBell => panes.Values.Any(p => p.BellBadge);
    public bool HasFailure => panes.Values.Any(p => p.Phase is SessionPhase.Failed or SessionPhase.Lost);

    public bool Broadcast
    {
        get => layout.Broadcast;
        set
        {
            if (layout.Broadcast == value) return;
            layout.Broadcast = value;
            Changed();
        }
    }

    public bool IsSplit => layout.IsSplit;
    public Guid? Zoomed => layout.Zoomed;

    /// Starts every pane that is not running yet.
    public void Start()
    {
        foreach (var pane in Panes.Where(p => p.Phase is SessionPhase.Connecting && p.Connection is null)) _ = pane.Start();
    }

    // ---- Panes ----

    public TerminalSessionModel? Pane(Guid id) => panes.GetValueOrDefault(id);
    public bool Contains(Guid id) => panes.ContainsKey(id);

    /// Splits the focused pane with a new one on `hostId`, which starts at once.
    public TerminalSessionModel? Split(string hostId, string label, SplitAxis axis)
    {
        var pane = Pool.NewPane(hostId, label);
        if (!Add(pane, axis)) return null;
        _ = pane.Start();
        return pane;
    }

    /// The focused pane's host, beside it: Split Right and Split Down.
    public TerminalSessionModel? SplitFocused(SplitAxis axis) => Split(Focused.HostId, Focused.HostLabel, axis);

    public bool Add(TerminalSessionModel pane, SplitAxis axis)
    {
        if (!layout.Split(pane.Id, axis)) return false;
        Attach(pane);
        Changed();
        return true;
    }

    /// Returns false for the last pane: closing that closes the tab.
    public bool Remove(Guid paneId)
    {
        if (!layout.Remove(paneId)) return false;
        if (panes.Remove(paneId, out var pane))
        {
            Detach(pane);
            pane.Close();
        }
        Changed();
        return true;
    }

    /// Closes the focused pane, or says the tab should close (Ctrl+Shift+W).
    public bool CloseFocused() => Remove(layout.Focused);

    public void Focus(Guid paneId)
    {
        if (layout.Focused == paneId) return;
        layout.Focus(paneId);
        Changed();
    }

    public void Focus(PaneDirection direction)
    {
        layout.Focus(direction, PaneArea);
        Changed();
    }

    public void FocusNext() { layout.FocusNext(); Changed(); }
    public void FocusPrevious() { layout.FocusPrevious(); Changed(); }
    public void ToggleZoom(Guid paneId) { layout.ToggleZoom(paneId); Changed(); }
    public void ToggleZoom() => ToggleZoom(layout.Focused);
    public void SetRatio(double ratio, IReadOnlyList<SplitSide> path) { layout.SetRatio(ratio, path); Changed(); }
    public void Equalize(IReadOnlyList<SplitSide> path) { layout.Equalize(path); Changed(); }

    /// Takes a pane out without ending it, for a tab of its own. Not the last one.
    public TerminalSessionModel? DetachPane(Guid paneId)
    {
        if (!panes.ContainsKey(paneId) || !layout.Remove(paneId)) return null;
        panes.Remove(paneId, out var pane);
        Detach(pane!);
        Changed();
        return pane;
    }

    /// Takes every pane of another tab, as it is laid out, beside one of this tab's panes.
    /// Their sessions keep running. Broadcast stops, so that no host joins it unseen.
    public bool Absorb(TerminalTabModel other, Guid besidePaneId, PaneDirection side)
    {
        if (ReferenceEquals(other, this) || layout.Panes.Count + other.layout.Panes.Count > PaneLayout.MaxPanes) return false;
        if (!layout.Insert(other.layout.Root, besidePaneId, side, other.layout.Focused)) return false;
        foreach (var pane in other.panes.Values.ToList())
        {
            other.Detach(pane);
            Attach(pane);
        }
        other.panes.Clear();
        other.Panes.Clear();
        layout.Broadcast = false;
        Changed();
        return true;
    }

    public bool Move(Guid paneId, Guid target, PaneDirection side)
    {
        var moved = layout.Move(paneId, target, side);
        if (moved) Changed();
        return moved;
    }

    public bool Swap(Guid a, Guid b)
    {
        var swapped = layout.Swap(a, b);
        if (swapped) Changed();
        return swapped;
    }

    /// Whether a drop of another tab's panes fits here.
    public bool Accepts(TerminalTabModel other) =>
        !ReferenceEquals(other, this) && layout.Panes.Count + other.layout.Panes.Count <= PaneLayout.MaxPanes;

    /// Ends every pane.
    public void CloseAll()
    {
        foreach (var pane in panes.Values.ToList()) pane.Close();
    }

    // ---- Input ----

    /// Text from the side panel: it goes where typing in the focused pane goes, so to every
    /// pane while broadcasting.
    public void Send(byte[] bytes) => Input(bytes, layout.Focused);

    /// The side panel sends to the focused pane, so that pane has to be up.
    public bool CanSend => Focused.IsLive;

    /// Typing in a pane: to it, or to every live pane while broadcasting.
    public void Input(byte[] bytes, Guid source)
    {
        foreach (var target in layout.TargetsForInputFrom(source)) panes.GetValueOrDefault(target)?.Send(bytes);
    }

    public void InputText(string text, Guid source) => Input(System.Text.Encoding.UTF8.GetBytes(text), source);

    /// The panes typing goes to from `source`, for drawing broadcast targets.
    public IReadOnlyList<Guid> InputTargets(Guid source) => layout.TargetsForInputFrom(source);

    // ---- Saving ----

    /// This tab's layout as a workspace: hosts, not sessions.
    public SplitNode<WorkspacePane> WorkspaceTree() =>
        layout.Root.Map(id => new WorkspacePane(panes.GetValueOrDefault(id)?.HostId ?? ""));

    /// What Ctrl+S suggests as the workspace's name.
    public string SuggestedWorkspaceName => CustomTitle ?? (layout.IsSplit ? null : Focused.HostLabel) ?? "Workspace";

    /// The tab as the next launch reopens it.
    public SavedTab? Snapshot() => SavedTab.FromLayout(CustomTitle, layout,
        id => panes.GetValueOrDefault(id) is { IsViewer: false } pane ? pane.HostId : null);

    // ---- Plumbing ----

    void Attach(TerminalSessionModel pane)
    {
        panes[pane.Id] = pane;
        if (!Pool.Panes.Contains(pane)) Pool.Panes.Add(pane);
        pane.PropertyChanged += PaneChanged;
    }

    void Detach(TerminalSessionModel pane) => pane.PropertyChanged -= PaneChanged;

    void PaneChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(IsLive));
        OnPropertyChanged(nameof(IsConnecting));
        OnPropertyChanged(nameof(HasBell));
        OnPropertyChanged(nameof(HasFailure));
        OnPropertyChanged(nameof(LiveCount));
        OnPropertyChanged(nameof(TabStatus));
    }

    void Changed()
    {
        Sync();
        LayoutVersion++;
        OnPropertyChanged(nameof(Focused));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Broadcast));
        OnPropertyChanged(nameof(IsSplit));
        OnPropertyChanged(nameof(Zoomed));
        OnPropertyChanged(nameof(IsLive));
    }

    /// Keeps `Panes` in layout order.
    void Sync()
    {
        var ordered = layout.Panes.Select(id => panes.GetValueOrDefault(id)).OfType<TerminalSessionModel>().ToList();
        for (var i = Panes.Count - 1; i >= 0; i--) if (!ordered.Contains(Panes[i])) Panes.RemoveAt(i);
        for (var i = 0; i < ordered.Count; i++)
        {
            var at = Panes.IndexOf(ordered[i]);
            if (at == i) continue;
            if (at >= 0) Panes.Move(at, i); else Panes.Insert(i, ordered[i]);
        }
    }
}
