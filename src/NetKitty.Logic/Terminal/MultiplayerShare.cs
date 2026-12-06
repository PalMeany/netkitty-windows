using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

/// How long a share lasts. The value is in seconds.
public enum ShareExpiry : ulong
{
    FifteenMinutes = 900,
    OneHour = 3600,
    FourHours = 14400,
    OneDay = 86400,
}

/// Who may type into the owner's shell.
public enum ShareTyping
{
    /// Viewers only watch. The owner's device drops every keystroke.
    Nobody,
    /// The owner turns typing on for each person, once they have joined.
    Chosen,
    /// Everyone who joins may type until the owner turns it off for them.
    Everyone,
}

public static class ShareChoiceText
{
    public static readonly ShareExpiry[] AllExpiries = [ShareExpiry.FifteenMinutes, ShareExpiry.OneHour, ShareExpiry.FourHours, ShareExpiry.OneDay];
    public static readonly ShareTyping[] AllTyping = [ShareTyping.Nobody, ShareTyping.Chosen, ShareTyping.Everyone];

    public static string Title(this ShareExpiry expiry) => expiry switch
    {
        ShareExpiry.FifteenMinutes => "15 minutes",
        ShareExpiry.OneHour => "1 hour",
        ShareExpiry.FourHours => "4 hours",
        _ => "24 hours",
    };

    public static string Title(this ShareTyping typing) => typing switch
    {
        ShareTyping.Nobody => "Only me",
        ShareTyping.Chosen => "People I pick",
        _ => "Everyone who joins",
    };

    /// Under each choice. `Everyone`'s is a warning.
    public static string Detail(this ShareTyping typing) => typing switch
    {
        ShareTyping.Nobody => "Everyone else only watches. Their keys never reach your shell.",
        ShareTyping.Chosen => "Everyone starts watching; you turn typing on for each person.",
        _ => "Whoever joins can type into your shell at once. Only for people you trust.",
    };
}

/// What the owner chose before sharing a terminal.
public sealed record ShareSettings
{
    public bool AllowLink { get; init; } = true;
    public ShareExpiry Expiry { get; init; } = ShareExpiry.OneHour;
    public ShareTyping Typing { get; init; } = ShareTyping.Nobody;
    /// Team members offered the share directly, with whether each may type.
    public IReadOnlyList<TerminalShareGrant> Grants { get; init; } = [];

    /// A share nobody can reach would only use up one of the account's four.
    public bool CanStart => AllowLink || Grants.Count > 0;

    public TerminalShareOptions Options => new(
        (ulong)Expiry, AllowLink,
        Grants.Select(g => new TerminalShareGrant(g.AccountId, Typing != ShareTyping.Nobody && g.CanType)).ToArray());
}

public enum ShareState { Starting, Live, Ended, Failed }

/// A viewer as the owner's list shows it. `Name` is the email, cleaned, or "Someone".
public sealed record ShareViewer(string Id, string AccountId, string Name, bool CanType);

/// The owner's side of a shared terminal: it forwards what the terminal shows and its size,
/// and writes viewers' keys to the shell only while that is allowed. Use it on the UI thread;
/// core callbacks come there through `post`.
public sealed partial class MultiplayerShare : ObservableObject
{
    public const string OwnerId = "owner";
    /// Under the server's 64 KiB frame, with room for the envelope.
    public const int ChunkSize = 16 * 1024;

    readonly Action<Action> post;
    readonly Func<DateTimeOffset> now;

    public Guid Id { get; } = Guid.NewGuid();
    /// The terminal pane this shares.
    public Guid PaneId { get; }
    public string Title { get; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsLive), nameof(IsOver), nameof(IsStarting))]
    private ShareState state = ShareState.Starting;
    /// Why it ended or failed, for `Ended` and `Failed`.
    [ObservableProperty] private string? endMessage;
    /// The link to hand out, when one was asked for. It holds the session key: never log it.
    [ObservableProperty] private string? link;
    /// Everyone watching, without the owner.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(WatchingTitle))]
    private IReadOnlyList<ShareViewer> participants = [];
    /// The owner's switch. Off, no keystroke from anyone reaches the shell.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(InputAllowedDetail))]
    private bool inputAllowed;
    [ObservableProperty] private ShareSettings settings = new();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ExpiresAt))]
    private DateTimeOffset? startedAt;

    /// Writes viewers' keys to the shell. The app points it at the pane.
    public Action<byte[]>? WriteToShell { get; set; }
    /// The terminal's size now, sent as soon as the share is up.
    public Func<(int Cols, int Rows)>? CurrentSize { get; set; }
    /// Called once when the share is over, for whoever keeps it.
    public Action? OnFinished { get; set; }

    volatile IMultiplayerSession? session;
    MultiplayerEvents? events;
    (ushort Cols, ushort Rows)? lastSize;
    /// Viewers the owner set typing for by hand, which "Everyone who joins" leaves alone.
    readonly HashSet<string> setByHand = [];

    public MultiplayerShare(Guid paneId, string title, Action<Action> post, Func<DateTimeOffset>? now = null)
    {
        PaneId = paneId;
        Title = title;
        this.post = post;
        this.now = now ?? (() => DateTimeOffset.Now);
    }

    public bool IsStarting => State == ShareState.Starting;
    public bool IsLive => State == ShareState.Live;
    public bool IsOver => State is ShareState.Ended or ShareState.Failed;
    public DateTimeOffset? ExpiresAt => StartedAt?.AddSeconds((ulong)Settings.Expiry);
    public string WatchingTitle => Participants.Count == 0 ? "Watching" : $"Watching ({Participants.Count})";
    public string InputAllowedDetail => InputAllowed
        ? "People you allow below can type into your shell."
        : "Off: no keystroke from anyone reaches your shell, whatever else is set.";

    public async Task Start(IMultiplayerBackend backend, ShareSettings settings)
    {
        if (State != ShareState.Starting || session is not null || this.events is not null) return;
        Settings = settings;
        var events = new MultiplayerEvents(post, Handle);
        this.events = events;
        IMultiplayerSession started;
        try
        {
            started = await backend.StartShare(settings.Options, events);
        }
        catch (Exception error)
        {
            events.Finish();
            if (this.events == events) this.events = null;
            if (!IsOver) Finish(ShareState.Failed, MultiplayerText.Failure(error));
            return;
        }
        if (State != ShareState.Starting)
        {
            // Stopped while it was starting.
            events.Finish();
            End(started);
            return;
        }
        session = started;
        Link = started.Link();
        StartedAt = now();
        State = ShareState.Live;
        InputAllowed = settings.Typing != ShareTyping.Nobody;
        started.AllowInput(InputAllowed);
        if (CurrentSize?.Invoke() is { } size) TerminalResized(size.Cols, size.Rows);
    }

    /// What the terminal just showed, exactly as it got it. Safe from any thread.
    public void TerminalOutput(ReadOnlySpan<byte> bytes)
    {
        if (session is not { } live || bytes.IsEmpty) return;
        try
        {
            for (var start = 0; start < bytes.Length; start += ChunkSize)
                live.SendOutput(bytes.Slice(start, Math.Min(ChunkSize, bytes.Length - start)).ToArray());
        }
        catch (ObjectDisposedException) { /* it ended on the UI thread meanwhile */ }
    }

    public void TerminalResized(int cols, int rows)
    {
        var size = ((ushort)Math.Clamp(cols, 1, ushort.MaxValue), (ushort)Math.Clamp(rows, 1, ushort.MaxValue));
        if (!IsLive || session is not { } live) return;
        if (lastSize == size) return;
        lastSize = size;
        live.Resize(size.Item1, size.Item2);
    }

    /// The owner's switch for all input. Off holds whatever each viewer was given.
    public void SetInputAllowed(bool allowed)
    {
        if (!IsLive) return;
        InputAllowed = allowed;
        session?.AllowInput(allowed);
    }

    public void SetCanType(string participantId, bool canType)
    {
        if (!IsLive || participantId == OwnerId) return;
        setByHand.Add(participantId);
        session?.SetCanType(participantId, canType);
        Participants = Participants.Select(p => p.Id == participantId ? p with { CanType = canType } : p).ToList();
    }

    public void Kick(string participantId)
    {
        if (!IsLive || participantId == OwnerId) return;
        session?.Kick(participantId);
        Participants = Participants.Where(p => p.Id != participantId).ToList();
    }

    public void Stop(string reason = "You stopped sharing.")
    {
        if (IsOver) return;
        if (session is { } live) End(live);
        Finish(ShareState.Ended, reason);
    }

    /// One event, on the UI thread. Public for tests; the core's callbacks come here.
    public void Handle(MultiplayerEvent e)
    {
        if (IsOver) return;
        switch (e)
        {
            case MultiplayerEvent.Input input:
                // The core already drops input from anyone not allowed; this is the owner's
                // own check on top, from what this device last heard.
                if (InputAllowed && Participants.Any(p => p.Id == input.ParticipantId && p.CanType))
                    WriteToShell?.Invoke(input.Bytes);
                break;
            case MultiplayerEvent.Presence presence:
                var viewers = presence.Participants.Where(p => !p.IsOwner && p.Id != OwnerId).Select(Viewer).ToList();
                if (Settings.Typing == ShareTyping.Everyone)
                {
                    for (var i = 0; i < viewers.Count; i++)
                    {
                        if (viewers[i].CanType || setByHand.Contains(viewers[i].Id)) continue;
                        setByHand.Add(viewers[i].Id);
                        session?.SetCanType(viewers[i].Id, true);
                        viewers[i] = viewers[i] with { CanType = true };
                    }
                }
                Participants = viewers;
                break;
            case MultiplayerEvent.Ended ended:
                var reason = UntrustedText.SingleLine(ended.Reason, 300);
                if (session is { } live) Dispose(live);
                session = null;
                Finish(ShareState.Ended, reason.Length == 0 ? "The share ended." : reason);
                break;
        }
    }

    static ShareViewer Viewer(ParticipantRecord p)
    {
        var email = UntrustedText.Visible(p.Email, 256);
        return new ShareViewer(p.Id, p.AccountId, email.Length == 0 ? "Someone" : email, p.CanType);
    }

    static void End(IMultiplayerSession live)
    {
        try { live.Stop(); } catch (Exception) { /* already gone */ }
        Dispose(live);
    }

    static void Dispose(IMultiplayerSession live) => (live as IDisposable)?.Dispose();

    void Finish(ShareState final, string message)
    {
        session = null;
        EndMessage = message;
        State = final;
        Link = null;
        Participants = [];
        InputAllowed = false;
        events?.Finish();
        events = null;
        WriteToShell = null;
        var done = OnFinished;
        OnFinished = null;
        done?.Invoke();
    }
}
