using System.Collections.Concurrent;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Terminal;

namespace NetKitty.Tests.Terminal;

/// A UI thread for tests: one thread with a SynchronizationContext, as the app's dispatcher
/// is, so that awaits and posts come back in order.
sealed class UiLoop : SynchronizationContext
{
    readonly BlockingCollection<(SendOrPostCallback, object?)> queue = new();

    /// Posts that arrive after the test has finished are dropped, as an app that quit drops them.
    public override void Post(SendOrPostCallback d, object? state)
    {
        try { queue.Add((d, state)); } catch (InvalidOperationException) { }
    }
    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

    /// Runs `body` on the loop until it finishes.
    public static void Run(Func<Task> body, int timeoutMs = 10_000)
    {
        var previous = Current;
        var loop = new UiLoop();
        SetSynchronizationContext(loop);
        try
        {
            var task = body();
            task.ContinueWith(_ => loop.queue.CompleteAdding(), TaskScheduler.Default);
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (!loop.queue.IsCompleted)
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("The UI loop did not finish.");
                if (loop.queue.TryTake(out var item, 50)) item.Item1(item.Item2);
            }
            task.GetAwaiter().GetResult();
        }
        finally
        {
            SetSynchronizationContext(previous);
        }
    }

    /// Waits on the loop until `condition` holds.
    public static async Task Until(Func<bool> condition, int timeoutMs = 5_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("The condition never held.");
            await Task.Delay(5);
        }
    }
}

/// Stands in for the core's connect calls. Each connect runs on another thread, as the
/// core's do, and can ask the verifier and prompter first.
sealed class FakeConnector : ISshConnector
{
    public int Connects;
    public PresentedHostKey? AskKey;
    public AuthPromptRequest? AskAuth;
    public Exception? Fail;
    public TaskCompletionSource? Gate;
    public readonly List<FakeLink> Links = [];
    public AuthPromptResponse? LastAnswer;

    public Task<ISshLink> ConnectHost(string hostId, HostKeyVerifier verifier, AuthPrompter prompter, CancelHandle cancel) =>
        Run(verifier, prompter);

    public Task<ISshLink> ConnectDirect(DirectConnection details, HostKeyVerifier verifier, AuthPrompter prompter, CancelHandle cancel) =>
        Run(verifier, prompter);

    Task<ISshLink> Run(HostKeyVerifier verifier, AuthPrompter prompter)
    {
        Interlocked.Increment(ref Connects);
        return Task.Run<ISshLink>(async () =>
        {
            if (Gate is not null) await Gate.Task;
            if (AskKey is not null && !await verifier.ConfirmNewHost(AskKey)) throw new CoreException.HostKeyRejected();
            if (AskAuth is not null)
            {
                var answer = await prompter.Prompt(AskAuth);
                LastAnswer = answer;
                if (answer is AuthPromptResponse.Cancelled) throw new CoreException.AuthCancelled();
            }
            if (Fail is not null) throw Fail;
            var link = new FakeLink();
            lock (Links) Links.Add(link);
            return link;
        });
    }

    public static PresentedHostKey Key(uint? jump = null) =>
        new("192.0.2.10", 22, "ssh-ed25519", "AAAA", "SHA256:abc", jump);

    public static AuthPromptRequest Password() =>
        new(AuthPromptKind.Password, "192.0.2.10", 22, "root", "", "", [new AuthPromptField("Password:", false)]);
}

sealed class FakeLink : ISshLink
{
    public volatile bool Closed;
    public readonly List<FakeChannel> Channels = [];
    public ConnectionLogEntry[] Entries = [];
    public SshConnection? Connection => null;
    public bool IsClosed() => Closed;
    public ConnectionLogEntry[] ConnectionLog() => Entries;
    public Task Close() { Closed = true; return Task.CompletedTask; }

    public Task<ITerminalChannel> OpenTerminal(uint cols, uint rows, string? term, TerminalDelegate @delegate, CancelHandle cancel)
    {
        var channel = new FakeChannel(@delegate, cols, rows, term);
        lock (Channels) Channels.Add(channel);
        return Task.FromResult<ITerminalChannel>(channel);
    }
}

sealed class FakeChannel(TerminalDelegate output, uint cols, uint rows, string? term) : ITerminalChannel
{
    public readonly TerminalDelegate Output = output;
    public readonly uint OpenedCols = cols, OpenedRows = rows;
    public readonly string? Term = term;
    public readonly ConcurrentQueue<byte[]> Written = new();
    public readonly ConcurrentQueue<(uint, uint)> Resizes = new();
    public volatile bool Closed;

    public Task Write(byte[] bytes) { Written.Enqueue(bytes); return Task.CompletedTask; }
    public Task Resize(uint c, uint r) { Resizes.Enqueue((c, r)); return Task.CompletedTask; }
    public Task Close() { Closed = true; return Task.CompletedTask; }

    public string WrittenText => System.Text.Encoding.UTF8.GetString(Written.SelectMany(b => b).ToArray());
    public byte[] WrittenBytes => Written.SelectMany(b => b).ToArray();
}

sealed class FakeScreen : ITerminalScreen
{
    public readonly List<byte> Bytes = [];
    public readonly List<string> Texts = [];
    public bool Accepts = true;
    public event EventHandler? OutputDrained;
    public bool CanAcceptOutput => Accepts;
    public void Show(byte[] bytes) => Bytes.AddRange(bytes);
    public void ShowText(string text) => Texts.Add(text);
    public void Drain() { Accepts = true; OutputDrained?.Invoke(this, EventArgs.Empty); }
    public string Text => System.Text.Encoding.UTF8.GetString(Bytes.ToArray());
}

/// A vault with what a test says, and no core.
sealed class FakeVault() : SessionVault(() => null)
{
    public List<HostRecord> HostList = [];
    public List<SnippetRecord> SnippetList = [];
    public List<IdentityRecord> IdentityList = [];
    public List<GroupRecord> GroupList = [];
    public override IReadOnlyList<HostRecord> Hosts() => HostList;
    public override IReadOnlyList<SnippetRecord> Snippets() => SnippetList;
    public override IReadOnlyList<IdentityRecord> Identities() => IdentityList;
    public override IReadOnlyList<GroupRecord> Groups() => GroupList;
}
