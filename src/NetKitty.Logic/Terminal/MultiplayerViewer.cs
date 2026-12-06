using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

/// What to join: a pasted link, or a share a team member offered.
public abstract record MultiplayerTarget
{
    public sealed record Link(string Url) : MultiplayerTarget
    {
        /// Never shows the link: its fragment is the session key.
        public override string ToString() => "Link(…)";
    }
    public sealed record Offered(string ShareId) : MultiplayerTarget;
}

/// The terminal a viewer's session feeds. The terminal tab implements it.
public interface IMultiplayerScreen
{
    /// Bytes for the terminal: the owner's output, and NetKitty's own dim status lines.
    void Show(byte[] bytes);
    /// The owner's terminal size, for the view to take.
    void Resize(int cols, int rows);
    /// The session is over and the tab ends, as a shell that exited. `message` was shown.
    void Ended(string message);
}

/// The viewer's side: a session, as far as the terminal tab can tell, whose output comes
/// from someone else's terminal. Keys go back only while the owner lets this viewer type.
/// Use it on the UI thread; core callbacks come there through `post`.
public sealed partial class MultiplayerViewer : ObservableObject
{
    readonly Action<Action> post;
    readonly IMultiplayerBackend backend;
    public MultiplayerTarget Target { get; }

    /// The owner let this viewer type.
    [ObservableProperty] private bool canType;
    [ObservableProperty] private string? participantId;
    [ObservableProperty] private bool isJoined;
    /// Why it ended, once it has.
    [ObservableProperty] private string? endedMessage;

    /// Told once when this viewer is done, for whoever keeps track of viewers.
    public Action? OnFinished { get; set; }

    IMultiplayerSession? session;
    MultiplayerEvents? events;
    IMultiplayerScreen? screen;

    public MultiplayerViewer(MultiplayerTarget target, IMultiplayerBackend backend, Action<Action> post)
    {
        Target = target;
        this.backend = backend;
        this.post = post;
    }

    /// Starts joining. Returns why it could not start at all, or null; a later failure ends
    /// the session through `screen.Ended`.
    public string? Start(IMultiplayerScreen screen)
    {
        if (Target is MultiplayerTarget.Link link && !MultiplayerText.IsTerminalShareLink(link.Url))
            return "That is not a shared session link.";
        if (this.events is not null || EndedMessage is not null) return "This shared session was already opened.";
        this.screen = screen;
        var events = new MultiplayerEvents(post, Handle);
        this.events = events;
        Note("Joining the shared session…");
        _ = Join(events);
        return null;
    }

    async Task Join(MultiplayerEvents events)
    {
        IMultiplayerSession joined;
        try
        {
            joined = Target switch
            {
                MultiplayerTarget.Link link => await backend.JoinLink(link.Url.Trim(), events),
                MultiplayerTarget.Offered offered => await backend.JoinOffered(offered.ShareId, events),
                _ => throw new ArgumentException("unknown target"),
            };
        }
        catch (Exception error)
        {
            if (this.events == events) End($"Could not join: {MultiplayerText.Failure(error)}");
            return;
        }
        if (this.events != events)
        {
            // Closed while joining.
            Leave(joined);
            return;
        }
        session = joined;
        IsJoined = true;
    }

    /// Keys typed here. Dropped unless the owner let this viewer type.
    public void Write(byte[] bytes)
    {
        if (!CanType || session is not { } live || bytes.Length == 0) return;
        live.SendInput(bytes);
    }

    /// The tab was closed: leave quietly.
    public void Terminate()
    {
        if (events is null && session is null) return;
        if (session is { } live) Leave(live);
        session = null;
        events?.Finish();
        events = null;
        IsJoined = false;
        CanType = false;
        screen = null;
        Done();
    }

    /// Leaves for a reason of this PC's own, such as a lock, and says so in the tab.
    public void Leave(string reason)
    {
        if (events is null && session is null) return;
        if (session is { } live) Leave(live);
        session = null;
        End($"You left the shared session: {reason}");
    }

    /// One event, on the UI thread. Public for tests; the core's callbacks come here.
    public void Handle(MultiplayerEvent e)
    {
        switch (e)
        {
            case MultiplayerEvent.Ready ready:
                ParticipantId = ready.ParticipantId;
                CanType = ready.CanType;
                Note(ready.CanType ? "Joined. You can type in this session." : "Joined. You are watching; you can’t type.");
                break;
            case MultiplayerEvent.Output output:
                screen?.Show(output.Bytes);
                break;
            case MultiplayerEvent.Resize resize:
                screen?.Resize(resize.Cols, resize.Rows);
                break;
            case MultiplayerEvent.Presence presence:
                if (presence.Participants.FirstOrDefault(p => p.Id == ParticipantId) is not { } me) return;
                if (me.CanType != CanType)
                {
                    CanType = me.CanType;
                    Note(CanType ? "The owner let you type." : "The owner turned off your typing.");
                }
                break;
            case MultiplayerEvent.Ended ended:
                if (session is { } live) (live as IDisposable)?.Dispose();
                session = null;
                End(ended.Reason.Length == 0 ? "The shared session ended." : $"The shared session ended: {ended.Reason}.");
                break;
        }
    }

    static void Leave(IMultiplayerSession live)
    {
        try { live.Stop(); } catch (Exception) { /* already gone */ }
        (live as IDisposable)?.Dispose();
    }

    void End(string message)
    {
        var text = UntrustedText.SingleLine(message, 500);
        Note(text);
        var ending = screen;
        session = null;
        events?.Finish();
        events = null;
        IsJoined = false;
        CanType = false;
        screen = null;
        EndedMessage = text;
        ending?.Ended(text);
        Done();
    }

    void Done()
    {
        var done = OnFinished;
        OnFinished = null;
        done?.Invoke();
    }

    /// A dim status line in the terminal. Server words in it are cleaned first, so they
    /// can't drive the terminal.
    void Note(string text) =>
        screen?.Show(Encoding.UTF8.GetBytes($"\r\n\u001b[2m--- {UntrustedText.SingleLine(text, 500)} ---\u001b[0m\r\n"));
}
