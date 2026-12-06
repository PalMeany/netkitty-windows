using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

/// Every shared terminal on this PC, as owner or viewer, so that a lock or sign-out can end
/// them all. Use it on the UI thread. `Shares` changes (and is raised) whenever a share is
/// added, removed, or goes live or ends, for the tab bar's "sharing" mark.
public sealed partial class MultiplayerCenter : ObservableObject
{
    readonly Action<Action> post;
    readonly Func<DateTimeOffset>? now;
    readonly Dictionary<Guid, MultiplayerShare> shares = [];
    readonly Dictionary<Guid, MultiplayerViewer> viewers = [];

    /// The core once there is one. Null makes viewers and offered shares fail as
    /// "not initialized".
    public IMultiplayerBackend? Backend { get; set; }

    /// Terminal panes that show someone else's session. They are never saved as a workspace
    /// or reopened: the session is gone by then.
    public HashSet<Guid> ViewerPanes { get; } = [];

    /// `post` runs an action on the UI thread (the app's DispatcherQueue; tests run it at once).
    public MultiplayerCenter(Action<Action> post, Func<DateTimeOffset>? now = null)
    {
        this.post = post;
        this.now = now;
    }

    /// The owner's shares, by the pane they share.
    public IReadOnlyDictionary<Guid, MultiplayerShare> Shares => shares;

    public MultiplayerShare? ShareFor(Guid paneId) => shares.GetValueOrDefault(paneId);

    /// A share for a pane. One pane has one share at a time; one that is over stays, so that
    /// its sheet can say why, until a new one takes its place.
    public MultiplayerShare MakeShare(Guid paneId, string title)
    {
        if (shares.GetValueOrDefault(paneId) is { IsOver: false } current) return current;
        if (shares.GetValueOrDefault(paneId) is { } old) old.PropertyChanged -= OnShareChanged;
        var share = new MultiplayerShare(paneId, title, post, now);
        share.PropertyChanged += OnShareChanged;
        shares[paneId] = share;
        OnPropertyChanged(nameof(Shares));
        return share;
    }

    void OnShareChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MultiplayerShare.State)) OnPropertyChanged(nameof(Shares));
    }

    void Remove(Guid paneId)
    {
        if (!shares.Remove(paneId, out var share)) return;
        share.PropertyChanged -= OnShareChanged;
        OnPropertyChanged(nameof(Shares));
    }

    /// Forgets a share that is over ("Share Again").
    public void Forget(Guid paneId)
    {
        if (shares.GetValueOrDefault(paneId)?.IsOver == true) Remove(paneId);
    }

    /// Forgets a share that never started, as when its sheet is closed.
    public void Discard(MultiplayerShare share)
    {
        if (share.State != ShareState.Starting || shares.GetValueOrDefault(share.PaneId) != share) return;
        Remove(share.PaneId);
    }

    /// Whether any pane of these is being shared now.
    public bool IsSharing(IEnumerable<Guid> paneIds) => paneIds.Any(id => shares.GetValueOrDefault(id)?.IsLive == true);

    /// A viewer for a new tab. Throws `CoreException.NotInitialized` without a core.
    public MultiplayerViewer MakeViewer(MultiplayerTarget target)
    {
        if (Backend is not { } backend) throw new CoreException.NotInitialized();
        var viewer = new MultiplayerViewer(target, backend, post);
        var key = Guid.NewGuid();
        viewers[key] = viewer;
        viewer.OnFinished = () => viewers.Remove(key);
        return viewer;
    }

    public int ViewerCount => viewers.Count;

    /// Shares team members offered this account, whose owner is online.
    public async Task<IReadOnlyList<OfferedTerminalShare>> OfferedShares()
    {
        if (Backend is not { } backend) throw new CoreException.NotInitialized();
        return (await backend.ListTerminalShares()).Where(s => !s.IsOwner && s.OwnerOnline).ToList();
    }

    /// On lock or sign-out: every share stops and every viewer leaves, saying why.
    public void StopAll(string reason)
    {
        foreach (var share in shares.Values.ToList())
        {
            share.PropertyChanged -= OnShareChanged;
            share.Stop(reason);
        }
        shares.Clear();
        foreach (var viewer in viewers.Values.ToList()) viewer.Leave(reason);
        viewers.Clear();
        OnPropertyChanged(nameof(Shares));
    }
}

/// Join Shared Session, as `JoinSessionSheet` on the Mac: paste a link, or pick a share a
/// team member offered. Opening the tab is the session manager's: `open` returns why it
/// could not, or null, and on null the sheet closes (`Close` is raised).
public sealed partial class JoinSessionModel : ObservableObject
{
    readonly MultiplayerCenter center;
    readonly Func<MultiplayerTarget, string?> open;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsLink), nameof(LinkHint)), NotifyCanExecuteChangedFor(nameof(JoinLinkCommand))]
    private string link = "";

    [ObservableProperty] private IReadOnlyList<OfferedTerminalShare> offered = [];
    [ObservableProperty] private string? error;

    public event Action? Close;

    public JoinSessionModel(MultiplayerCenter center, Func<MultiplayerTarget, string?> open)
    {
        this.center = center;
        this.open = open;
    }

    public bool IsLink => MultiplayerText.IsTerminalShareLink(Link);
    /// Under the field, while what is there is not a session link.
    public string? LinkHint => Link.Length > 0 && !IsLink ? MultiplayerText.NotALink : null;

    /// "You may type" or "Watch only", for an offered share's row.
    public static string OfferedDetail(OfferedTerminalShare share) => share.CanType ? "You may type" : "Watch only";

    /// Loads the offered shares, when signed in. A server without shares has nothing to
    /// offer; a pasted link still says why.
    public async Task Load()
    {
        try { Offered = await center.OfferedShares(); }
        catch (Exception failure)
        {
            if (!MultiplayerText.IsUnsupported(failure)) Error = UntrustedText.SingleLine(failure.DisplayMessage(), 500);
        }
    }

    [RelayCommand(CanExecute = nameof(IsLink))]
    void JoinLink()
    {
        if (IsLink) Open(new MultiplayerTarget.Link(Link));
    }

    [RelayCommand]
    void JoinOffered(OfferedTerminalShare share) => Open(new MultiplayerTarget.Offered(share.Id));

    void Open(MultiplayerTarget target)
    {
        if (open(target) is { } problem)
        {
            Error = problem;
            return;
        }
        Link = "";
        Close?.Invoke();
    }
}
