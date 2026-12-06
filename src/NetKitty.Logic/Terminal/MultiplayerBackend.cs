using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

/// What shared terminals need from the core, as the multiplayer part of `TeamsBackend` on
/// the Mac. `CoreMultiplayerBackend` in the app; a fake in tests, so nothing needs a server.
public interface IMultiplayerBackend
{
    /// `StartMultiplayer`, typed as the session interface so tests can fake it.
    Task<IMultiplayerSession> StartShare(TerminalShareOptions options, MultiplayerDelegate @delegate);
    /// `JoinMultiplayerLink`: a pasted link.
    Task<IMultiplayerSession> JoinLink(string link, MultiplayerDelegate @delegate);
    /// `JoinMultiplayerShare`: a share a team member offered this account.
    Task<IMultiplayerSession> JoinOffered(string shareId, MultiplayerDelegate @delegate);
    /// Shares this account owns or was offered.
    Task<OfferedTerminalShare[]> ListTerminalShares();
    Task<TeamRecord[]> ListTeams();
    Task<TeamMemberRecord[]> ListTeamMembers(string teamId);
}

public sealed class CoreMultiplayerBackend(INetKittyCore core) : IMultiplayerBackend
{
    public async Task<IMultiplayerSession> StartShare(TerminalShareOptions options, MultiplayerDelegate @delegate) =>
        await core.StartMultiplayer(options, @delegate);
    public async Task<IMultiplayerSession> JoinLink(string link, MultiplayerDelegate @delegate) =>
        await core.JoinMultiplayerLink(link, @delegate);
    public async Task<IMultiplayerSession> JoinOffered(string shareId, MultiplayerDelegate @delegate) =>
        await core.JoinMultiplayerShare(shareId, @delegate);
    public Task<OfferedTerminalShare[]> ListTerminalShares() => core.ListTerminalShares();
    public Task<TeamRecord[]> ListTeams() => core.ListTeams();
    public Task<TeamMemberRecord[]> ListTeamMembers(string teamId) => core.ListTeamMembers(teamId);
}

/// Words and checks shared by both sides, as the bits of `TeamsSupport` and `ShareLink`
/// that shared terminals use on the Mac.
public static class MultiplayerText
{
    public const string SessionsUnsupported =
        "This server doesn’t support shared sessions yet. They need a NetKitty server with teams turned on.";

    /// A route the server does not have.
    public static bool IsUnsupported(Exception error) =>
        error is CoreException.Server server && server.@status is 404 or 405 or 501;

    /// A failure as one line for the UI, with whatever the server put in it cleaned.
    public static string Failure(Exception error) =>
        IsUnsupported(error) ? SessionsUnsupported : UntrustedText.SingleLine(error.DisplayMessage(), 500);

    /// `…/terminal-share#<secret>`. Only the shape is checked; the core checks the rest. The
    /// fragment holds the session key, so nothing logs a link.
    public static bool IsTerminalShareLink(string text)
    {
        var trimmed = text.Trim();
        var hash = trimmed.IndexOf('#');
        return hash >= 0 && hash + 1 < trimmed.Length && trimmed[..hash].EndsWith("/terminal-share", StringComparison.Ordinal);
    }

    /// The Share Session sheet's subtitle.
    public static string ShareSubtitle(string title) =>
        $"People you let in watch {title} live, end-to-end encrypted. They need an account on your server.";

    /// Why a pane can't be shared, in the order the Mac checks.
    public static string NotShareableReason(bool signedIn, bool isLocal) =>
        !signedIn ? "Sign in to share a session. Sharing goes through your NetKitty server."
        : isLocal ? "Only SSH sessions can be shared. Sharing a shell on this PC would hand the PC to whoever may type."
        : "Connect first: only a live session can be shared.";

    public const string JoinNeedsSignIn =
        "Sign in to join a shared session. Viewers need an account on the same server as the owner.";
    public const string NotALink = "That is not a session link. It looks like …/terminal-share#…";
    public const string LinkWarning =
        "The link holds the session key. Send it privately, not through anything the NetKitty server runs.";
    public const string ViewersSeeEverything =
        "Viewers see everything this terminal shows from now on, including passwords a program echoes. "
        + "Up to 16 people can watch, and the server can see who joins.";
    public const string NobodyCanJoin = "Make a link or offer it to someone, or nobody can join.";
}

/// What a shared terminal reports, in order.
public abstract record MultiplayerEvent
{
    public sealed record Ready(string ParticipantId, bool CanType) : MultiplayerEvent;
    public sealed record Output(byte[] Bytes) : MultiplayerEvent;
    public sealed record Resize(ushort Cols, ushort Rows) : MultiplayerEvent;
    public sealed record Input(string ParticipantId, byte[] Bytes) : MultiplayerEvent;
    public sealed record Presence(ParticipantRecord[] Participants) : MultiplayerEvent;
    public sealed record Ended(string Reason) : MultiplayerEvent;
}

/// `MultiplayerDelegate`, called on a core thread. It only queues, and posts one drain at a
/// time to the UI thread, which handles the queue in order, so output never overtakes
/// output and a burst costs one post.
public sealed class MultiplayerEvents : MultiplayerDelegate
{
    readonly Action<Action> post;
    readonly System.Collections.Concurrent.ConcurrentQueue<MultiplayerEvent> queue = new();
    volatile Action<MultiplayerEvent>? handler;
    volatile bool closed;
    int scheduled;

    /// `post` runs an action on the UI thread; `handler` gets each event there.
    public MultiplayerEvents(Action<Action> post, Action<MultiplayerEvent> handler)
    {
        this.post = post;
        this.handler = handler;
    }

    void Enqueue(MultiplayerEvent e)
    {
        if (closed) return;
        if (e is MultiplayerEvent.Ended) closed = true;
        queue.Enqueue(e);
        if (Interlocked.Exchange(ref scheduled, 1) == 0) post(Drain);
    }

    void Drain()
    {
        Volatile.Write(ref scheduled, 0);
        while (queue.TryDequeue(out var e))
        {
            if (handler is not { } handle) { queue.Clear(); return; }
            handle(e);
        }
    }

    /// Nothing more is handled, even what is queued.
    public void Finish()
    {
        closed = true;
        handler = null;
        queue.Clear();
    }

    public void OnReady(string participantId, bool canType) => Enqueue(new MultiplayerEvent.Ready(participantId, canType));
    public void OnOutput(byte[] bytes) => Enqueue(new MultiplayerEvent.Output(bytes));
    public void OnResize(ushort cols, ushort rows) => Enqueue(new MultiplayerEvent.Resize(cols, rows));
    public void OnInput(string participantId, byte[] bytes) => Enqueue(new MultiplayerEvent.Input(participantId, bytes));
    public void OnPresence(ParticipantRecord[] participants) => Enqueue(new MultiplayerEvent.Presence(participants));
    public void OnEnded(string reason) => Enqueue(new MultiplayerEvent.Ended(reason));
}
