using System.Threading.Channels;
using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

public abstract record SessionPhase
{
    public sealed record Connecting : SessionPhase;
    public sealed record Running : SessionPhase;
    /// The shell ended, and the connection may still be up.
    public sealed record Ended(uint? ExitStatus) : SessionPhase;
    public sealed record Lost : SessionPhase;
    public sealed record Failed(string Message) : SessionPhase;
}

/// What carries a pane, as of its last start.
public enum SessionTransport { Ssh, Telnet, Serial, Local }

/// One terminal pane: a shell on a shared connection, or a Telnet or serial session, as
/// `TerminalSessionModel` on the Mac. Use it from the UI thread.
public sealed partial class TerminalSessionModel : ObservableObject
{
    public Guid Id { get; } = Guid.NewGuid();
    public string HostId { get; }
    public string HostLabel { get; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsLive), nameof(IsConnecting), nameof(Failure), nameof(EndedLine))]
    private SessionPhase phase = new SessionPhase.Connecting();
    /// Whole seconds until the next automatic try, while counting down.
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(EndedLine))] private int? reconnectSecondsLeft;
    /// Why the last automatic try failed, for the bar under the terminal.
    [ObservableProperty] private string? reconnectError;
    /// The bell rang while this pane was out of sight. Cleared when it is shown.
    [ObservableProperty] private bool bellBadge;
    /// What the remote side set as its title. From the server, so untrusted.
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Title))] private string remoteTitle = "";
    [ObservableProperty] private ManagedConnection? connection;
    [ObservableProperty] private SessionTransport transport = SessionTransport.Ssh;
    /// The steps of a Telnet or serial attempt, which has no shared connection to keep them.
    [ObservableProperty] private ConnectionLog streamLog = ConnectionLog.Empty;

    public ReconnectSchedule ReconnectSchedule { get; } = new();

    /// `TERM` for the next shell. Settings set it; an open shell keeps its own.
    public string Term { get; set; } = TerminalSettings.DefaultTerminalType;
    /// Reopen the shell when the connection drops. Settings set it.
    public bool AutoReconnect { get; set; }
    /// Typed into the shell once it is up, for a snippet run on this host. Used once.
    public byte[]? StartupInput { get; set; }
    /// Backspace sends Ctrl-H (0x08) instead of DEL, as the host says. Applies at once.
    public bool BackspaceSendsControlH { get; set; }
    /// The clock the reconnect countdown reads. Tests replace it.
    public Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.Now;
    /// The route to use instead of the pool's. Tests set it.
    public Func<string, SessionRoute>? RouteOverride { get; set; }

    /// Writes what the server sends to a file while set: Start Recording, or the host's
    /// session log setting. Only output, never what is typed.
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsRecording))] private SessionRecorder? recorder;
    /// The log file being written, once it exists.
    [ObservableProperty] private string? recordingFile;
    /// Why the log could not be written.
    [ObservableProperty] private string? recordingError;

    public bool IsRecording => Recorder is not null;

    /// The last lines of output as plain text, for Ask AI.
    public TerminalTextTail Tail { get; } = new();

    /// The view showing this pane, while one is attached: search, copy and focus go to it.
    [ObservableProperty] private ITerminalPaneView? view;

    /// Bytes the screen got, after charset decoding: session logs and multiplayer listen here.
    public event Action<byte[]>? OutputTapped;
    /// The pane's size changed: multiplayer sends it to viewers.
    public event Action<int, int>? SizeTapped;

    readonly ConnectionPool pool;
    readonly TerminalScreenSlot screen = new();
    ITerminalChannel? session;
    TerminalOutputPump? pump;
    Channel<Func<ITerminalChannel, Task>>? input;
    CancellationTokenSource? resizeDelay;
    CancellationTokenSource? reconnectTicker;
    int generation;
    /// Stops the shell being opened. The core closes whatever arrives after that.
    CancelHandle? openCancel;
    object? ownHistory;
    TerminalTextCodec? codec;
    string? charset;

    /// What the view last reported, 80x25 until then.
    public (int Cols, int Rows) Size { get; private set; } = (80, 25);

    public TerminalSessionModel(string hostId, string hostLabel, ConnectionPool pool)
    {
        HostId = hostId;
        HostLabel = hostLabel;
        this.pool = pool;
        screen.OutputDrained += (_, _) => pump?.Wake();
    }

    /// The screen this pane writes to. The view attaches to it.
    public TerminalScreenSlot Screen => screen;

    public ConnectionPool Pool => pool;

    /// The host's character set, as saved; null is UTF-8. Output is decoded from it and typed
    /// text encoded to it. A change applies at once: every charset offered has one byte per
    /// character, so nothing is half done.
    public string? Charset
    {
        get => charset;
        set
        {
            if (charset == value) return;
            charset = value;
            codec = TerminalTextCodec.Create(value);
        }
    }

    public string Title
    {
        get
        {
            var remote = UntrustedText.SingleLine(RemoteTitle, 60);
            return remote.Length == 0 ? HostLabel : $"{HostLabel} — {remote}";
        }
    }

    public bool IsLive => Phase is SessionPhase.Running;
    public bool IsConnecting => Phase is SessionPhase.Connecting;
    public string? Failure => Phase is SessionPhase.Failed failed ? failed.Message : null;

    /// The connection screen's log: the shared connection's, or this pane's own for Telnet
    /// and serial.
    public ConnectionLog CurrentLog => Connection?.Log ?? StreamLog;

    /// The bar under a terminal that has stopped, or null while it runs or connects.
    public string? EndedLine => Phase switch
    {
        SessionPhase.Ended { ExitStatus: { } status } => $"The session ended with status {status}.",
        SessionPhase.Ended => "Disconnected.",
        SessionPhase.Lost when ReconnectSecondsLeft is { } seconds => $"The connection dropped. Reconnecting in {seconds} s…",
        SessionPhase.Lost when ReconnectSchedule.Current is ReconnectSchedule.State.GaveUp gaveUp =>
            $"The connection dropped. Could not reconnect after {gaveUp.Attempts} tries.",
        SessionPhase.Lost => "The connection dropped.",
        _ => null,
    };

    void ApplySettings()
    {
        Term = pool.Settings.TerminalType;
        AutoReconnect = pool.Settings.AutoReconnect;
        if (pool.Vault.Host(HostId) is { } host)
        {
            BackspaceSendsControlH = host.Backspace == "ctrl_h";
        }
    }

    // ---- Lifecycle ----

    /// Connects if needed, then opens a shell. Also what Reconnect does.
    public async Task Start()
    {
        if (viewer is not null)
        {
            StartViewing(viewer);
            return;
        }
        var current = ++generation;
        ApplySettings();
        pool.NotifyStarting(this);
        switch (RouteOverride?.Invoke(HostId) ?? pool.Route(HostId))
        {
            case SessionRoute.Stream stream:
                Transport = stream.Target.Kind switch
                {
                    StreamKind.Telnet => SessionTransport.Telnet,
                    StreamKind.Local => SessionTransport.Local,
                    _ => SessionTransport.Serial,
                };
                await OpenStream(stream.Target, current);
                return;
            case SessionRoute.Unavailable unavailable:
                Phase = new SessionPhase.Failed(unavailable.Message);
                return;
        }
        Transport = SessionTransport.Ssh;
        var ssh = await ConnectSsh(current);
        if (ssh is null) return;
        await OpenShell(ssh, current);
    }

    /// The shared SSH connection, once it is up. Null when it did not come up, with the phase
    /// saying why, or when a newer start took over.
    async Task<ISshLink?> ConnectSsh(int current)
    {
        Phase = new SessionPhase.Connecting();
        Connection ??= pool.Acquire(HostId, Id);
        if (Connection is not { } connection)
        {
            Phase = new SessionPhase.Failed("The vault is not available.");
            return null;
        }
        connection.CheckAlive();
        // The pane that starts an attempt asks its questions: the first holder may be one with
        // no view (an SFTP browser left from a closed tab), and then the host key or password
        // card never showed and the screen stood at its step.
        if (connection.IsIdleForReconnect) connection.Present(Id);
        connection.Connect();
        var ssh = await connection.WaitForConnection();
        if (current != generation) return null;
        if (ssh is null)
        {
            Phase = connection.State switch
            {
                ConnectionState.Failed { Problem: ConnectionProblem.Message m } => new SessionPhase.Failed(m.Text),
                // The view shows the blocking review for a changed key.
                ConnectionState.Failed { Problem: ConnectionProblem.HostKeyChanged } => new SessionPhase.Connecting(),
                _ => new SessionPhase.Ended(null),
            };
            return null;
        }
        return ssh;
    }

    async Task OpenShell(ISshLink ssh, int current)
    {
        // The host's charset as saved now, so that the first output already decodes.
        Charset = pool.Vault.Host(HostId)?.Charset;
        var opened = Size;
        var pump = MakePump(current);
        var cancel = new CancelHandle();
        openCancel = cancel;
        Connection?.NoteOpening("a shell");
        try
        {
            var channel = await ssh.OpenTerminal((uint)opened.Cols, (uint)opened.Rows, Term, pump, cancel);
            if (current != generation)
            {
                pump.Stop();
                return;
            }
            Opened(channel, pump);
            Connection?.NoteOpened("The shell");
            if (Size != opened) QueueResize(Size.Cols, Size.Rows);
        }
        catch (Exception error)
        {
            pump.Stop();
            if (current != generation) return;
            Phase = error.IsUserChoice() ? new SessionPhase.Ended(null) : new SessionPhase.Failed(error.DisplayMessage());
            if (!error.IsUserChoice()) Connection?.NoteFailed(error.DisplayMessage());
        }
        finally
        {
            if (ReferenceEquals(openCancel, cancel)) openCancel = null;
        }
    }

    static string StreamName(StreamKind kind, bool opening) => (kind, opening) switch
    {
        (StreamKind.Telnet, true) => "a Telnet session",
        (StreamKind.Telnet, false) => "The Telnet session",
        (StreamKind.Local, true) => "a local shell",
        (StreamKind.Local, false) => "The local shell",
        (_, true) => "the serial port",
        _ => "The serial port",
    };

    /// Opens a Telnet, serial or local terminal. It has no shared connection: the pane keeps its own
    /// log, and its own Logs entry.
    async Task OpenStream(StreamTarget target, int current)
    {
        Phase = new SessionPhase.Connecting();
        Charset = pool.Vault.Host(HostId)?.Charset;
        StreamLog = ConnectionLog.Begin(target.LogTarget, Now())
            .Opening(StreamName(target.Kind, opening: true), Now());
        EndOwnHistory(dropped: false);
        ownHistory = target.History is { } history ? pool.History?.Begin(history) : null;
        var opened = Size;
        var pump = MakePump(current);
        var cancel = new CancelHandle();
        openCancel = cancel;
        try
        {
            var channel = await target.Open((uint)opened.Cols, (uint)opened.Rows, Term, pump, cancel);
            if (current != generation)
            {
                pump.Stop();
                _ = CloseQuietly(channel);
                return;
            }
            Opened(channel, pump);
            StreamLog = StreamLog.Opened(StreamName(target.Kind, opening: false), Now());
            if (ownHistory is not null)
            {
                pool.History?.Connected(ownHistory);
                pool.History?.Opened(ownHistory, AttemptChannel.Shell);
            }
            if (Size != opened) QueueResize(Size.Cols, Size.Rows);
        }
        catch (Exception error)
        {
            pump.Stop();
            if (current != generation) return;
            if (error.IsUserChoice())
            {
                Phase = new SessionPhase.Ended(null);
                StreamLog = StreamLog.Cancelled(Now());
                if (ownHistory is not null) pool.History?.Cancelled(ownHistory);
            }
            else
            {
                Phase = new SessionPhase.Failed(error.DisplayMessage());
                StreamLog = StreamLog.Fail(error.DisplayMessage(), Now());
                if (ownHistory is not null) pool.History?.Failed(ownHistory, error.DisplayMessage());
            }
            ownHistory = null;
        }
        finally
        {
            if (ReferenceEquals(openCancel, cancel)) openCancel = null;
        }
    }

    void Opened(ITerminalChannel channel, TerminalOutputPump pump)
    {
        this.pump = pump;
        session = channel;
        StartInputLoop(channel);
        Phase = new SessionPhase.Running();
    }

    void EndOwnHistory(bool dropped)
    {
        if (ownHistory is not { } entry) return;
        ownHistory = null;
        pool.History?.Ended(entry, dropped);
    }

    /// Where the core's output goes: decoded from the host's charset, to the screen and any
    /// listener.
    TerminalOutputPump MakePump(int current) => new(
        feed: raw =>
        {
            var bytes = codec?.Decode(raw) ?? raw;
            screen.Show(bytes);
            Tail.Append(bytes);
            Recorder?.Append(bytes);
            OutputTapped?.Invoke(bytes);
        },
        closed: status => ShellClosed(status, current),
        canFeed: () => screen.CanAcceptOutput);

    /// Keystrokes and resizes go through one queue, so they stay in order however long a
    /// write takes.
    void StartInputLoop(ITerminalChannel channel)
    {
        input?.Writer.TryComplete();
        var queue = Channel.CreateUnbounded<Func<ITerminalChannel, Task>>(new UnboundedChannelOptions { SingleReader = true });
        input = queue;
        if (StartupInput is { } pending)
        {
            StartupInput = null;
            var bytes = Encoded(pending);
            queue.Writer.TryWrite(c => c.Write(bytes));
        }
        _ = Task.Run(async () =>
        {
            await foreach (var item in queue.Reader.ReadAllAsync())
            {
                try { await item(channel); } catch (Exception) { /* the close reports it */ }
            }
        });
    }

    void ShellClosed(uint? status, int current)
    {
        if (current != generation) return;
        session = null;
        pump = null;
        input?.Writer.TryComplete();
        input = null;
        Connection?.CheckAlive();
        if (Connection?.Ssh is { } ssh && !ssh.IsClosed()) Phase = new SessionPhase.Ended(status);
        else Phase = status is null ? new SessionPhase.Lost() : new SessionPhase.Ended(status);
        EndOwnHistory(dropped: Phase is SessionPhase.Lost);
        if (Phase is SessionPhase.Lost) ConnectionDropped();
    }

    /// Stops opening, at whatever stage that has reached. The call that is waiting then fails
    /// with `Cancelled`, and that is what moves the phase on.
    public void CancelConnecting()
    {
        if (Phase is not SessionPhase.Connecting) return;
        StopAutoReconnect();
        if (openCancel is not null) openCancel.Cancel();
        else if (Connection?.State is ConnectionState.Connecting) Connection.Cancel();
        else
        {
            generation++;
            Phase = new SessionPhase.Ended(null);
        }
    }

    public void Reconnect()
    {
        if (IsLive) return;
        StopAutoReconnect();
        screen.ShowText("\r\n\u001b[2m--- reconnecting ---\u001b[0m\r\n");
        _ = Start();
    }

    /// Ends this pane's shell. The connection stays while another pane uses it.
    public void Disconnect()
    {
        if (viewer is not null)
        {
            viewer.Leave("You left the session.");
            Phase = new SessionPhase.Ended(null);
            return;
        }
        StopAutoReconnect();
        generation++;
        openCancel?.Cancel();
        EndOwnHistory(dropped: false);
        var closing = session;
        session = null;
        pump?.Stop();
        pump = null;
        input?.Writer.TryComplete();
        input = null;
        Phase = new SessionPhase.Ended(null);
        if (closing is not null) _ = CloseQuietly(closing);
    }

    /// The pane is gone for good: its view can go too.
    public event Action? Closed;

    public void Close()
    {
        Disconnect();
        StopRecording();
        Closed?.Invoke();
        pool.Release(HostId, Id);
        pool.Panes.Remove(this);
        Connection = null;
    }

    static async Task CloseQuietly(ITerminalChannel channel)
    {
        try { await channel.Close(); } catch (Exception) { /* already gone */ }
    }

    // ---- Reconnecting on its own ----

    /// The connection went away without the user ending it.
    public void ConnectionDropped()
    {
        if (!AutoReconnect || Phase is not SessionPhase.Lost) return;
        ReconnectError = null;
        ReconnectSchedule.Dropped(Now());
        TickReconnect();
    }

    /// Reconnect Now in the bar: the next try starts at once.
    public void ReconnectNow()
    {
        if (!ReconnectSchedule.BeginNow())
        {
            Reconnect();
            return;
        }
        AttemptReconnect();
    }

    /// Cancel in the bar: the pane stays as it is, with Reconnect.
    public void CancelAutoReconnect() => StopAutoReconnect();

    void StopAutoReconnect()
    {
        reconnectTicker?.Cancel();
        reconnectTicker = null;
        ReconnectSchedule.Cancel();
        ReconnectSecondsLeft = null;
        ReconnectError = null;
    }

    /// Moves the countdown on, and starts the try when its time comes. Returns whether to
    /// keep ticking.
    public bool TickReconnect()
    {
        var time = Now();
        if (ReconnectSchedule.BeginIfDue(time))
        {
            ReconnectSecondsLeft = null;
            AttemptReconnect();
            return false;
        }
        ReconnectSecondsLeft = ReconnectSchedule.SecondsLeft(time);
        OnPropertyChanged(nameof(EndedLine));
        if (ReconnectSecondsLeft is null) return false;
        if (reconnectTicker is null)
        {
            var stop = new CancellationTokenSource();
            reconnectTicker = stop;
            var context = SynchronizationContext.Current;
            _ = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    try { await Task.Delay(250, stop.Token); } catch (OperationCanceledException) { return; }
                    var keepGoing = new TaskCompletionSource<bool>();
                    void Tick()
                    {
                        if (stop.IsCancellationRequested) { keepGoing.TrySetResult(false); return; }
                        var more = TickReconnect();
                        if (!more && ReferenceEquals(reconnectTicker, stop)) reconnectTicker = null;
                        keepGoing.TrySetResult(more);
                    }
                    if (context is null) Tick(); else context.Post(_ => Tick(), null);
                    if (!await keepGoing.Task) return;
                }
            });
        }
        return true;
    }

    void AttemptReconnect()
    {
        reconnectTicker?.Cancel();
        reconnectTicker = null;
        ReconnectSecondsLeft = null;
        screen.ShowText("\r\n\u001b[2m--- reconnecting ---\u001b[0m\r\n");
        _ = AttemptAndFinish();
    }

    async Task AttemptAndFinish()
    {
        await Start();
        FinishAutoAttempt();
    }

    /// After an automatic try: done, or on to the next one. A failed try keeps the terminal on
    /// screen with the countdown, rather than the connection screen, until the last.
    public void FinishAutoAttempt()
    {
        if (ReconnectSchedule.Current is not ReconnectSchedule.State.Trying) return;
        switch (Phase)
        {
            case SessionPhase.Running:
                ReconnectSchedule.Succeeded(Now());
                ReconnectError = null;
                break;
            case SessionPhase.Connecting:
                // A changed host key waits for the user, and that is not something to retry.
                StopAutoReconnect();
                break;
            case SessionPhase.Failed failed:
                ReconnectError = failed.Message;
                RetryLater();
                break;
            default:
                RetryLater();
                break;
        }
    }

    void RetryLater()
    {
        ReconnectSchedule.AttemptFailed(Now());
        if (ReconnectSchedule.IsActive)
        {
            Phase = new SessionPhase.Lost();
            TickReconnect();
        }
        else if (Phase is SessionPhase.Ended)
        {
            // Given up. A failure keeps the connection screen, which shows the log.
            Phase = new SessionPhase.Lost();
        }
        OnPropertyChanged(nameof(EndedLine));
    }

    // ---- Watching someone else's session ----

    MultiplayerViewer? viewer;

    /// The owner's size while watching a shared session: the page draws at it rather than
    /// fitting the pane.
    [ObservableProperty] private (int Cols, int Rows)? fixedSize;

    /// Watching another person's shared terminal, not a shell of our own.
    public bool IsViewer => viewer is not null;
    public MultiplayerViewer? Viewer => viewer;

    /// Makes this pane a viewer of a shared session. Call before `Start`.
    public void Watch(MultiplayerViewer watching) => viewer = watching;

    void StartViewing(MultiplayerViewer watching)
    {
        Phase = new SessionPhase.Connecting();
        StreamLog = ConnectionLog.Begin(null, Now()).Opening("the shared session", Now());
        if (watching.Start(new ViewerScreen(this)) is { } error)
        {
            Phase = new SessionPhase.Failed(error);
            StreamLog = StreamLog.Fail(error, Now());
            return;
        }
        Phase = new SessionPhase.Running();
        StreamLog = StreamLog.Opened("The shared session", Now());
    }

    sealed class ViewerScreen(TerminalSessionModel pane) : IMultiplayerScreen
    {
        public void Show(byte[] bytes)
        {
            pane.screen.Show(bytes);
            pane.Tail.Append(bytes);
        }

        public void Resize(int cols, int rows) => pane.FixedSize = (cols, rows);

        /// The viewer has already written the reason into the terminal.
        public void Ended(string message) => pane.Phase = new SessionPhase.Ended(null);
    }

    // ---- Recording output ----

    /// Starts writing output to a new file. Output from before this is not in it.
    public void StartRecording(SessionRecorder recorder)
    {
        StopRecording();
        RecordingError = null;
        RecordingFile = null;
        recorder.OnOpened += path => { if (ReferenceEquals(Recorder, recorder)) RecordingFile = path; };
        recorder.OnFailed += message =>
        {
            if (!ReferenceEquals(Recorder, recorder)) return;
            RecordingError = message;
            Recorder = null;
        };
        Recorder = recorder;
    }

    public void StopRecording()
    {
        var recorder = Recorder;
        Recorder = null;
        if (recorder is not null) _ = recorder.Stop();
    }

    // ---- Bell ----

    /// The bell rang. Out of sight, the pane is marked until it is shown. Returns whether to
    /// play the sound or the flash.
    public bool BellRang(BellMode mode, bool shown)
    {
        if (mode == BellMode.None) return false;
        if (!shown) BellBadge = true;
        return true;
    }

    public void BellSeen()
    {
        if (BellBadge) BellBadge = false;
    }

    // ---- From the view ----

    /// Typed or pasted text, as the page sends it (UTF-8).
    public void SendText(string text) => Send(System.Text.Encoding.UTF8.GetBytes(text));

    public void Send(byte[] bytes)
    {
        if (viewer is not null)
        {
            // A viewer's keys reach the owner's shell only when the owner lets them type.
            if (viewer.CanType && IsLive) viewer.Write(bytes);
            return;
        }
        if (BackspaceSendsControlH && Array.IndexOf(bytes, (byte)0x7f) >= 0)
        {
            bytes = (byte[])bytes.Clone();
            for (var i = 0; i < bytes.Length; i++) if (bytes[i] == 0x7f) bytes[i] = 0x08;
        }
        var encoded = Encoded(bytes);
        input?.Writer.TryWrite(c => c.Write(encoded));
    }

    /// Typed UTF-8 in the host's charset.
    byte[] Encoded(byte[] bytes) => codec?.Encode(bytes) ?? bytes;

    /// A live resize reports every step. Only where it stops matters to the server.
    public void SizeChanged(int cols, int rows)
    {
        if (cols <= 0 || rows <= 0 || viewer is not null) return;
        Size = (cols, rows);
        SizeTapped?.Invoke(cols, rows);
        resizeDelay?.Cancel();
        var delay = new CancellationTokenSource();
        resizeDelay = delay;
        var context = SynchronizationContext.Current;
        _ = Task.Delay(40, delay.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            void Send() { if (!delay.IsCancellationRequested) QueueResize(cols, rows); }
            if (context is null) Send(); else context.Post(_ => Send(), null);
        }, TaskScheduler.Default);
    }

    void QueueResize(int cols, int rows) => input?.Writer.TryWrite(c => c.Resize((uint)cols, (uint)rows));

    public void TitleChanged(string title) => RemoteTitle = title;
}
