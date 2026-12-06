using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

/// What a connection needs the user to answer, inline on the connection screen.
public abstract record ConnectionPrompt
{
    public abstract string Id { get; }

    public sealed record NewHostKey(PresentedHostKey Key) : ConnectionPrompt
    {
        public override string Id => $"key-{Key.JumpIndex?.ToString() ?? "dest"}-{Key.FingerprintSha256}";
    }

    public sealed record Auth(AuthPromptRequest Request) : ConnectionPrompt
    {
        public override string Id =>
            $"auth-{Request.JumpIndex?.ToString() ?? "dest"}-{Request.Name}-{Request.Instructions}-{Request.Fields.Length}";
    }
}

public abstract record ConnectionProblem
{
    /// There is no "connect anyway": the user reviews both fingerprints.
    public sealed record HostKeyChanged(string Host, ushort Port, string[] Trusted, PresentedHostKey Presented) : ConnectionProblem;
    public sealed record Message(string Text) : ConnectionProblem;
}

public abstract record ConnectionState
{
    public sealed record Idle : ConnectionState;
    public sealed record Connecting : ConnectionState;
    public sealed record Connected : ConnectionState;
    public sealed record Failed(ConnectionProblem Problem) : ConnectionState;
    /// It was up, and it dropped.
    public sealed record Lost : ConnectionState;

    public static readonly ConnectionState IdleState = new Idle();
}

/// How the pool reaches the core's connect calls. The real one calls `NetKittyCore`; tests
/// pass a fake, as there is no SSH server here.
public interface ISshConnector
{
    Task<ISshLink> ConnectHost(string hostId, HostKeyVerifier verifier, AuthPrompter prompter, CancelHandle cancel);
    Task<ISshLink> ConnectDirect(DirectConnection details, HostKeyVerifier verifier, AuthPrompter prompter, CancelHandle cancel);
}

/// The parts of `SshConnection` sessions use, so that tests can stand in for it.
public interface ISshLink
{
    bool IsClosed();
    ConnectionLogEntry[] ConnectionLog();
    Task<ITerminalChannel> OpenTerminal(uint cols, uint rows, string? term, TerminalDelegate @delegate, CancelHandle cancel);
    Task Close();
    /// The core's object, for SFTP and forwards. Null in tests.
    SshConnection? Connection { get; }
}

/// The parts of `TerminalSession` a pane uses.
public interface ITerminalChannel
{
    Task Write(byte[] bytes);
    Task Resize(uint cols, uint rows);
    Task Close();
}

sealed class CoreSshLink(SshConnection ssh) : ISshLink
{
    public SshConnection? Connection => ssh;
    public bool IsClosed() => ssh.IsClosed();
    public ConnectionLogEntry[] ConnectionLog() => ssh.ConnectionLog();
    public async Task<ITerminalChannel> OpenTerminal(uint cols, uint rows, string? term, TerminalDelegate @delegate, CancelHandle cancel) =>
        new CoreTerminalChannel(await ssh.OpenTerminal(cols, rows, term, @delegate, cancel));
    public Task Close() => ssh.Close();
}

sealed class CoreTerminalChannel(TerminalSession session) : ITerminalChannel
{
    public Task Write(byte[] bytes) => session.Write(bytes);
    public Task Resize(uint cols, uint rows) => session.Resize(cols, rows);
    public Task Close() => session.Close();
}

sealed class CoreSshConnector(NetKittyCore core) : ISshConnector
{
    public async Task<ISshLink> ConnectHost(string hostId, HostKeyVerifier verifier, AuthPrompter prompter, CancelHandle cancel) =>
        new CoreSshLink(await core.ConnectHost(hostId, verifier, prompter, cancel));
    public async Task<ISshLink> ConnectDirect(DirectConnection details, HostKeyVerifier verifier, AuthPrompter prompter, CancelHandle cancel) =>
        new CoreSshLink(await core.ConnectDirect(details, verifier, prompter, cancel));
}

/// One SSH connection to a saved host, shared by every terminal pane, file browser and port
/// forward on that host, so that a second tab does not sign in again. As `ManagedConnection`
/// on the Mac. Use it from the UI thread; the core's questions arrive on its own threads and
/// are posted to the UI thread's context.
public sealed partial class ManagedConnection : ObservableObject
{
    public string HostId { get; }

    [ObservableProperty] private ConnectionState state = ConnectionState.IdleState;
    [ObservableProperty] private ConnectionPrompt? prompt;
    /// Who shows `Prompt`, so that two panes on one host do not both ask.
    [ObservableProperty] private Guid? presenter;
    /// The steps of the current or last attempt, for the connection screen.
    [ObservableProperty] private ConnectionLog log = ConnectionLog.Empty;
    /// The jump hosts and proxy of the current or last attempt, worked out when it starts.
    [ObservableProperty] private ConnectionRoute route = ConnectionRoute.Direct;
    /// Where on the route the last attempt failed, when the error says.
    [ObservableProperty] private ConnectionRoute.Point? failedAt;

    public ISshLink? Ssh { get; private set; }

    /// Works the route out from the vault as it is now. Set by the pool.
    public Func<ConnectionRoute>? ResolveRoute { get; set; }
    /// What prompts call the destination when the route has jump hosts. Set by the pool.
    public string DestinationName { get; set; } = "Destination";
    /// `user@address:port`, for the log. Set by the pool.
    public string? Target { get; set; }
    /// Set for a quick connect: the details to connect with, as there is no saved host.
    public DirectConnection? Direct { get; set; }
    /// The Logs section's record of this connection's attempts. Set by the pool.
    public IConnectionAttempts? History { get; set; }
    public ConnectionAttemptTarget? HistoryTarget { get; set; }
    object? historyEntry;

    public Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.Now;
    /// How long between checks that an idle connection is still up.
    public TimeSpan WatchInterval { get; set; } = TimeSpan.FromSeconds(2);

    readonly ISshConnector connector;
    readonly SynchronizationContext? ui = SynchronizationContext.Current;
    readonly HashSet<Guid> holders = [];
    CancelHandle? cancelHandle;
    TaskCompletionSource<bool>? hostKeyReply;
    TaskCompletionSource<AuthPromptResponse>? authReply;
    readonly List<TaskCompletionSource<ISshLink?>> waiters = [];
    CancellationTokenSource? watcher;
    int coreLogSeen;

    public ManagedConnection(string hostId, ISshConnector connector)
    {
        HostId = hostId;
        this.connector = connector;
    }

    public bool IsIdleForReconnect => State is ConnectionState.Idle or ConnectionState.Failed or ConnectionState.Lost;
    public bool IsConnecting => State is ConnectionState.Connecting;
    public bool IsConnected => State is ConnectionState.Connected;

    internal void Post(Action action)
    {
        if (ui is null || SynchronizationContext.Current == ui) action();
        else ui.Post(_ => action(), null);
    }

    // ---- Holders ----

    public void Retain(Guid holder)
    {
        holders.Add(holder);
        Presenter ??= holder;
    }

    /// Returns true when nobody is left, and the pool can drop this connection.
    public bool Release(Guid holder)
    {
        holders.Remove(holder);
        if (Presenter == holder) Presenter = holders.Count > 0 ? holders.First() : null;
        if (holders.Count > 0) return false;
        Cancel();
        Close();
        return true;
    }

    /// Lets another pane answer the open question, as when the one asking is closed.
    public void Present(Guid holder)
    {
        if (holders.Contains(holder)) Presenter = holder;
    }

    // ---- Connecting ----

    /// Starts connecting if needed. Everyone waiting shares the one attempt.
    public void Connect()
    {
        if (!IsIdleForReconnect) return;
        var cancel = new CancelHandle();
        cancelHandle = cancel;
        State = new ConnectionState.Connecting();
        Route = ResolveRoute?.Invoke() ?? ConnectionRoute.Direct;
        FailedAt = null;
        coreLogSeen = 0;
        Log = ConnectionLog.Begin(Target, Now());
        historyEntry = HistoryTarget is { } target ? History?.Begin(target) : null;
        var bridge = new ConnectionBridge(this);
        _ = Run(bridge, cancel);
    }

    async Task Run(ConnectionBridge bridge, CancelHandle cancel)
    {
        ISshLink ssh;
        try
        {
            ssh = Direct is { } direct
                ? await connector.ConnectDirect(direct, bridge, bridge, cancel)
                : await connector.ConnectHost(HostId, bridge, bridge, cancel);
        }
        catch (Exception error)
        {
            Post(() => Finish(error));
            return;
        }
        Post(() => Finish(ssh));
    }

    void Finish(ISshLink ssh)
    {
        cancelHandle = null;
        // Everyone may have left while this was finishing.
        if (holders.Count == 0)
        {
            State = ConnectionState.IdleState;
            if (historyEntry is not null) History?.Cancelled(historyEntry);
            ResolveWaiters(null);
            _ = CloseQuietly(ssh);
            return;
        }
        Ssh = ssh;
        State = new ConnectionState.Connected();
        Log = Log.Connected(Now());
        if (historyEntry is not null) History?.Connected(historyEntry);
        NoteCoreLog();
        ResolveWaiters(ssh);
        Watch(ssh);
    }

    void Finish(Exception error)
    {
        cancelHandle = null;
        AnswerOpenPrompts();
        FailedAt = ConnectionRoute.PointOf(error);
        switch (error)
        {
            case CoreException.HostKeyChanged changed:
                State = new ConnectionState.Failed(new ConnectionProblem.HostKeyChanged(
                    changed.@host, changed.@port, changed.@trustedFingerprints, changed.@presented));
                Log = Log.Fail("The host key has changed since it was trusted", Now());
                if (historyEntry is not null) History?.Failed(historyEntry, "The host key has changed");
                break;
            case var _ when error.IsUserChoice():
                State = ConnectionState.IdleState;
                Log = Log.Cancelled(Now());
                if (historyEntry is not null) History?.Cancelled(historyEntry);
                break;
            default:
                var message = error.DisplayMessage();
                State = new ConnectionState.Failed(new ConnectionProblem.Message(message));
                Log = Log.Fail(message, Now());
                if (historyEntry is not null) History?.Failed(historyEntry, message);
                break;
        }
        ResolveWaiters(null);
    }

    /// Stops the attempt. The connect call then fails with `Cancelled`, and that is what
    /// moves the state on. It does nothing once the connection is up.
    public void Cancel()
    {
        if (State is not ConnectionState.Connecting) return;
        cancelHandle?.Cancel();
        AnswerOpenPrompts();
    }

    /// Waits for the current attempt. Null means it did not end in a connection, and
    /// `State` says why.
    public Task<ISshLink?> WaitForConnection()
    {
        switch (State)
        {
            case ConnectionState.Connected: return Task.FromResult(Ssh);
            case ConnectionState.Connecting:
                var waiter = new TaskCompletionSource<ISshLink?>(TaskCreationOptions.RunContinuationsAsynchronously);
                waiters.Add(waiter);
                return waiter.Task;
            default: return Task.FromResult<ISshLink?>(null);
        }
    }

    void ResolveWaiters(ISshLink? value)
    {
        var pending = waiters.ToList();
        waiters.Clear();
        foreach (var waiter in pending) waiter.TrySetResult(value);
    }

    /// Nothing else reports a dropped connection when only SFTP or a forward is using it.
    void Watch(ISshLink ssh)
    {
        watcher?.Cancel();
        var stop = new CancellationTokenSource();
        watcher = stop;
        _ = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try { await Task.Delay(WatchInterval, stop.Token); } catch (OperationCanceledException) { return; }
                if (ssh.IsClosed())
                {
                    Post(() => { if (!stop.IsCancellationRequested) MarkLost(); });
                    return;
                }
            }
        });
    }

    /// Notices a connection that has gone before the watcher does, as when its shell has
    /// just dropped, so that the next connect dials again.
    public void CheckAlive()
    {
        if (State is ConnectionState.Connected && Ssh is { } ssh && ssh.IsClosed()) MarkLost();
    }

    void MarkLost()
    {
        if (State is not ConnectionState.Connected) return;
        Ssh = null;
        State = new ConnectionState.Lost();
        if (historyEntry is not null) History?.Ended(historyEntry, dropped: true);
    }

    /// Ends the connection and everything on it.
    public void Close()
    {
        watcher?.Cancel();
        watcher = null;
        var ssh = Ssh;
        Ssh = null;
        if (State is ConnectionState.Connected)
        {
            State = ConnectionState.IdleState;
            if (historyEntry is not null) History?.Ended(historyEntry, dropped: false);
        }
        if (ssh is not null) _ = CloseQuietly(ssh);
    }

    static async Task CloseQuietly(ISshLink ssh)
    {
        try { await ssh.Close(); } catch (Exception) { /* already gone */ }
    }

    // ---- Log ----

    /// A pane opening its channel on the connection: a shell or SFTP.
    public void NoteOpening(string what) => Log = Log.Opening(what, Now());

    public void NoteOpened(string what)
    {
        Log = Log.Opened(what, Now());
        if (historyEntry is not null) History?.Opened(historyEntry, what == "SFTP" ? AttemptChannel.Sftp : AttemptChannel.Shell);
        // Opening a shell sends the environment and asks for the agent, so the core may
        // have more to say now.
        NoteCoreLog();
    }

    /// Copies what the core logged since the last look: each hop, the proxy, and what the
    /// host refused.
    public void NoteCoreLog()
    {
        if (Ssh is not { } ssh) return;
        ConnectionLogEntry[] entries;
        try { entries = ssh.ConnectionLog(); } catch (Exception) { return; }
        NoteCoreLog(entries);
    }

    public void NoteCoreLog(IReadOnlyList<ConnectionLogEntry> entries)
    {
        if (entries.Count <= coreLogSeen) return;
        var log = Log;
        for (var i = coreLogSeen; i < entries.Count; i++)
        {
            log = log.Core(entries[i], Now());
            if (entries[i].Level == ConnectionLogLevel.Warning && historyEntry is not null) History?.Warned(historyEntry, entries[i].Message);
        }
        Log = log;
        coreLogSeen = entries.Count;
    }

    public void NoteFailed(string message) => Log = Log.Fail(message, Now());

    /// Who asks a question: null for the destination of a direct route, which needs no name,
    /// and otherwise the hop or the destination by name.
    public string? AskerName(uint? jumpIndex)
    {
        if (jumpIndex is null && Route.Hops.Count == 0) return null;
        return jumpIndex is null ? $"Destination · {DestinationName}" : Route.Name(jumpIndex, DestinationName);
    }

    // ---- Prompts ----

    internal Task<bool> AskHostKey(PresentedHostKey key)
    {
        if (State is not ConnectionState.Connecting) return Task.FromResult(false);
        Log = Log.NewHostKey(key.FingerprintSha256, AskerName(key.JumpIndex), Now());
        hostKeyReply?.TrySetResult(false);
        var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        hostKeyReply = reply;
        Prompt = new ConnectionPrompt.NewHostKey(key);
        return reply.Task;
    }

    internal Task<AuthPromptResponse> AskAuth(AuthPromptRequest request)
    {
        if (State is not ConnectionState.Connecting) return Task.FromResult<AuthPromptResponse>(new AuthPromptResponse.Cancelled());
        Log = Log.AuthPrompt(request.Kind == AuthPromptKind.Password ? "a password" : "answers to its questions",
            AskerName(request.JumpIndex), Now());
        authReply?.TrySetResult(new AuthPromptResponse.Cancelled());
        var reply = new TaskCompletionSource<AuthPromptResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        authReply = reply;
        Prompt = new ConnectionPrompt.Auth(request);
        return reply.Task;
    }

    public void AnswerHostKey(bool trust)
    {
        if (hostKeyReply is not null && State is ConnectionState.Connecting) Log = Log.HostKeyAnswered(trust, Now());
        if (Prompt is ConnectionPrompt.NewHostKey) Prompt = null;
        hostKeyReply?.TrySetResult(trust);
        hostKeyReply = null;
    }

    /// Answers are secrets: they go to the core and nowhere else.
    public void AnswerAuth(AuthPromptResponse response)
    {
        if (Prompt is ConnectionPrompt.Auth) Prompt = null;
        authReply?.TrySetResult(response);
        authReply = null;
    }

    void AnswerOpenPrompts()
    {
        AnswerHostKey(false);
        AnswerAuth(new AuthPromptResponse.Cancelled());
    }

    /// Replaces the trusted key after the user reviewed both fingerprints, and connects.
    public void ReplaceKeyAndReconnect(Action<PresentedHostKey> replaceKnownHost)
    {
        if (State is not ConnectionState.Failed { Problem: ConnectionProblem.HostKeyChanged changed }) return;
        replaceKnownHost(changed.Presented);
        State = ConnectionState.IdleState;
        Connect();
    }

    /// The core's foreign traits for one attempt, called on core threads. Each question is
    /// posted to the UI thread and waits there for the user.
    sealed class ConnectionBridge(ManagedConnection owner) : HostKeyVerifier, AuthPrompter
    {
        public Task<bool> ConfirmNewHost(PresentedHostKey key)
        {
            var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            owner.Post(() => owner.AskHostKey(key).ContinueWith(t => reply.TrySetResult(t.Result), TaskScheduler.Default));
            return reply.Task;
        }

        public Task<AuthPromptResponse> Prompt(AuthPromptRequest request)
        {
            var reply = new TaskCompletionSource<AuthPromptResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            owner.Post(() => owner.AskAuth(request).ContinueWith(t => reply.TrySetResult(t.Result), TaskScheduler.Default));
            return reply.Task;
        }
    }
}

/// What a connection reports to the Logs section. `ConnectionHistory` implements it; the
/// pool takes any.
public interface IConnectionAttempts
{
    object? Begin(ConnectionAttemptTarget target);
    void Connected(object entry);
    void Opened(object entry, AttemptChannel channel);
    void Warned(object entry, string message);
    void Failed(object entry, string reason);
    void Cancelled(object entry);
    void Ended(object entry, bool dropped);
}

public enum AttemptChannel { Shell, Sftp }

/// Who a connection attempt is to, for the Logs section.
public sealed record ConnectionAttemptTarget(
    string HostId, string HostLabel, string Address, string? Username, string? QuickConnect = null, string? ProtocolName = null);
