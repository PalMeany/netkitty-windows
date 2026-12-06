using NetKitty.Core.Ffi;
using NetKitty.Logic.Vault;

namespace NetKitty.Logic.Forwards;

/// Where a forward stands on this PC.
public abstract record ForwardStatus
{
    public sealed record Stopped : ForwardStatus;
    public sealed record Connecting : ForwardStatus;
    public sealed record Running(ushort Port) : ForwardStatus;
    public sealed record Failed(string Message) : ForwardStatus;

    public static readonly ForwardStatus StoppedNow = new Stopped();
}

/// A connection a forward runs on. The core's `SshConnection`, unless a test fakes it.
public interface IForwardConnection
{
    Task<IForwardHandle> StartSavedForward(string forwardId);
    bool IsClosed { get; }
    Task Close();
}

public interface IForwardHandle
{
    ushort Port { get; }
    Task Stop();
}

/// Opens the connection a host's forwards run on.
public interface IForwardConnector
{
    Task<IForwardConnection> Connect(string hostId, CancellationToken cancel);
}

/// Connects through the core. A forward has no window to ask in, so a host whose key is not
/// trusted yet, or that asks for a password the vault does not have, fails with a message
/// that says to connect in a terminal first. The terminal area can supply a verifier and a
/// prompter that ask instead, through `VaultHooks`.
public sealed class CoreForwardConnector(Func<NetKittyCore?> core) : IForwardConnector
{
    public const string UnknownHostMessage =
        "This host’s key is not trusted yet. Connect to it in a terminal once, then start the forward.";
    public const string NeedsAnswerMessage =
        "This host asks for something the vault does not have, such as a password. Save it in the host’s identity, or connect in a terminal first.";

    sealed class RefuseNew : HostKeyVerifier
    {
        public Task<bool> ConfirmNewHost(PresentedHostKey key) => Task.FromResult(false);
    }

    sealed class RefusePrompts : AuthPrompter
    {
        public Task<AuthPromptResponse> Prompt(AuthPromptRequest request) =>
            Task.FromResult<AuthPromptResponse>(new AuthPromptResponse.Cancelled());
    }

    sealed class Connection(SshConnection ssh) : IForwardConnection
    {
        public async Task<IForwardHandle> StartSavedForward(string forwardId) => new Handle(await ssh.StartSavedForward(forwardId));
        public bool IsClosed => ssh.IsClosed();
        public Task Close() => ssh.Close();
    }

    sealed class Handle(PortForwardHandle handle) : IForwardHandle
    {
        public ushort Port => handle.Port();
        public Task Stop() => handle.Stop();
    }

    public async Task<IForwardConnection> Connect(string hostId, CancellationToken cancel)
    {
        var c = core() ?? throw new CoreException.Locked();
        using var handle = new CancelHandle();
        using var registration = cancel.Register(handle.Cancel);
        var verifier = VaultHooks.ForwardHostKeyVerifier?.Invoke() ?? new RefuseNew();
        var prompter = VaultHooks.ForwardAuthPrompter?.Invoke() ?? new RefusePrompts();
        try
        {
            return new Connection(await c.ConnectHost(hostId, verifier, prompter, handle));
        }
        catch (CoreException.HostKeyRejected) when (verifier is RefuseNew)
        {
            throw new InvalidOperationException(UnknownHostMessage);
        }
        catch (CoreException.AuthCancelled) when (prompter is RefusePrompts)
        {
            throw new InvalidOperationException(NeedsAnswerMessage);
        }
    }
}

/// What is running, per saved forward. This is local state: a forward's record syncs, and
/// whether it is running on this PC does not. Forwards on one host share its connection.
public sealed class ForwardsModel
{
    sealed class HostConnection
    {
        public required Task<IForwardConnection> Ready { get; init; }
        public required CancellationTokenSource Cancel { get; init; }
        public int Users;
    }

    sealed class Running
    {
        public required string HostId { get; init; }
        public IForwardHandle? Handle;
    }

    readonly IForwardConnector connector;
    readonly SynchronizationContext? context;
    readonly TimeSpan watchInterval;
    readonly Dictionary<string, ForwardStatus> statuses = [];
    readonly Dictionary<string, Running> running = [];
    readonly Dictionary<string, HostConnection> connections = [];
    CancellationTokenSource? watcher;

    /// Raised on the creating thread's context when any status changes.
    public event Action<string>? StatusChanged;

    public ForwardsModel(IForwardConnector connector, TimeSpan? watchInterval = null)
    {
        this.connector = connector;
        context = SynchronizationContext.Current;
        this.watchInterval = watchInterval ?? TimeSpan.FromSeconds(2);
    }

    public ForwardStatus Status(string id) => statuses.GetValueOrDefault(id) ?? ForwardStatus.StoppedNow;

    public bool IsActive(string id) => running.ContainsKey(id);

    void Post(Action action)
    {
        if (context is null || SynchronizationContext.Current == context) action();
        else context.Post(_ => action(), null);
    }

    void Set(string id, ForwardStatus status)
    {
        statuses[id] = status;
        StatusChanged?.Invoke(id);
    }

    /// Starts a saved forward: connects to its host (or shares the connection that is up), then
    /// asks the core to listen.
    public void Start(PortForwardRecord record)
    {
        var id = record.ItemId();
        if (id.Length == 0 || running.ContainsKey(id)) return;
        running[id] = new Running { HostId = record.HostId };
        Set(id, new ForwardStatus.Connecting());
        var host = Acquire(record.HostId);
        _ = Task.Run(async () =>
        {
            try
            {
                var connection = await host.Ready;
                var handle = await connection.StartSavedForward(id);
                Post(() => DidStart(id, handle));
            }
            catch (Exception error)
            {
                Post(() =>
                {
                    if (!running.ContainsKey(id)) return;
                    StopRunning(id);
                    Set(id, ErrorText.IsUserChoice(error) ? ForwardStatus.StoppedNow : new ForwardStatus.Failed(Message(error)));
                });
            }
        });
    }

    static string Message(Exception error) => error is InvalidOperationException ? error.Message : ErrorText.Display(error);

    HostConnection Acquire(string hostId)
    {
        if (connections.TryGetValue(hostId, out var existing) && !(existing.Ready.IsCompletedSuccessfully && existing.Ready.Result.IsClosed) && !existing.Ready.IsFaulted && !existing.Ready.IsCanceled)
        {
            existing.Users++;
            return existing;
        }
        var cancel = new CancellationTokenSource();
        var created = new HostConnection { Ready = connector.Connect(hostId, cancel.Token), Cancel = cancel, Users = 1 };
        connections[hostId] = created;
        return created;
    }

    void Release(string hostId)
    {
        if (!connections.TryGetValue(hostId, out var connection)) return;
        if (--connection.Users > 0) return;
        connections.Remove(hostId);
        connection.Cancel.Cancel();
        _ = connection.Ready.ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully) _ = t.Result.Close();
        }, TaskScheduler.Default);
    }

    void DidStart(string id, IForwardHandle handle)
    {
        if (!running.TryGetValue(id, out var entry))
        {
            // Stopped while it was starting.
            _ = handle.Stop();
            return;
        }
        entry.Handle = handle;
        Set(id, new ForwardStatus.Running(handle.Port));
        EnsureWatching();
    }

    /// Checks every couple of seconds that the connections under running forwards are up.
    void EnsureWatching()
    {
        if (watcher is not null) return;
        var mine = watcher = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            while (!mine.IsCancellationRequested)
            {
                try { await Task.Delay(watchInterval, mine.Token); }
                catch (OperationCanceledException) { return; }
                Post(Watch);
            }
        });
    }

    void Watch()
    {
        foreach (var (id, entry) in running.ToList())
        {
            if (entry.Handle is null) continue;
            if (connections.TryGetValue(entry.HostId, out var connection) && connection.Ready.IsCompletedSuccessfully
                && !connection.Ready.Result.IsClosed) continue;
            StopRunning(id);
            Set(id, new ForwardStatus.Failed("The connection dropped."));
        }
        if (running.Count == 0)
        {
            watcher?.Cancel();
            watcher = null;
        }
    }

    public void Stop(string id)
    {
        var handle = running.GetValueOrDefault(id)?.Handle;
        StopRunning(id);
        Set(id, ForwardStatus.StoppedNow);
        if (handle is not null) _ = handle.Stop();
    }

    /// Cancels an attempt that has not reached the running state.
    public void Cancel(string id) => Stop(id);

    public void StopAll()
    {
        foreach (var id in running.Keys.ToList()) Stop(id);
    }

    void StopRunning(string id)
    {
        if (!running.Remove(id, out var entry)) return;
        Release(entry.HostId);
    }
}
