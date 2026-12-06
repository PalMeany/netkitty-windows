using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

/// What a pane draws on: the terminal page in the app, a recorder in tests. Called on the
/// UI thread.
public interface ITerminalScreen
{
    void Show(byte[] bytes);
    void ShowText(string text);
    /// False while the screen has as much unparsed output as it takes. The pump then waits
    /// for `OutputDrained`, and the core's queue fills behind it: that is the backpressure
    /// that slows `yes` to what the page can draw.
    bool CanAcceptOutput { get; }
    event EventHandler? OutputDrained;
}

/// A bounded queue between the core thread that delivers terminal output and the UI thread
/// that feeds the page, as `TerminalOutputQueue` on the Mac.
///
/// `Push` blocks while the queue is full: the core's own queue fills behind the blocked
/// delegate, its reader stops pulling from the channel, and the SSH window closes on the
/// server. `Close` releases it at once.
public sealed class TerminalOutputQueue
{
    readonly object gate = new();
    readonly Queue<byte[]> chunks = new();
    int headOffset;
    int queuedBytes;
    bool closed;
    readonly int capacity;

    /// The most ever queued, so that tests can prove the bound.
    public int PeakBytes { get; private set; }

    public TerminalOutputQueue(int capacity = 1 << 20) => this.capacity = capacity;

    /// Returns false when the queue was closed and the bytes were dropped. Blocks while
    /// full. A single chunk larger than the capacity is let through once the queue is
    /// empty, so that it can never wait forever.
    public bool Push(byte[] bytes)
    {
        lock (gate)
        {
            while (!closed && queuedBytes > 0 && queuedBytes + bytes.Length > capacity) Monitor.Wait(gate);
            if (closed) return false;
            chunks.Enqueue(bytes);
            queuedBytes += bytes.Length;
            PeakBytes = Math.Max(PeakBytes, queuedBytes);
            return true;
        }
    }

    /// Takes up to `limit` bytes in order, splitting a chunk if it has to.
    public byte[] Pop(int limit)
    {
        lock (gate)
        {
            var size = Math.Min(limit, queuedBytes);
            var output = new byte[size];
            var filled = 0;
            while (filled < size && chunks.Count > 0)
            {
                var chunk = chunks.Peek();
                var take = Math.Min(chunk.Length - headOffset, size - filled);
                Buffer.BlockCopy(chunk, headOffset, output, filled, take);
                filled += take;
                headOffset += take;
                if (headOffset == chunk.Length)
                {
                    chunks.Dequeue();
                    headOffset = 0;
                }
            }
            queuedBytes -= filled;
            Monitor.PulseAll(gate);
            return output;
        }
    }

    public bool IsEmpty { get { lock (gate) return queuedBytes == 0; } }

    /// Releases a blocked `Push`, and makes every later one a no-op.
    public void Close()
    {
        lock (gate)
        {
            closed = true;
            chunks.Clear();
            headOffset = 0;
            queuedBytes = 0;
            Monitor.PulseAll(gate);
        }
    }
}

/// The `TerminalDelegate`: takes output on a core thread and feeds it on the UI thread, a
/// slice at a time, giving the UI thread back between slices so the app keeps responding
/// however fast output arrives. Output is fully delivered before the close. As
/// `TerminalOutputPump` on the Mac, plus the page's pace: it feeds only while the screen
/// takes more.
public sealed class TerminalOutputPump : TerminalDelegate
{
    /// One feed. Small enough for the page to parse well within a frame or two.
    public const int SliceBytes = 64 * 1024;
    /// How many slices one UI turn may feed before giving the thread back.
    public const int SlicesPerTurn = 4;

    readonly TerminalOutputQueue queue;
    readonly object gate = new();
    bool scheduled;
    (uint? Status, bool Delivered)? pendingClose;
    readonly Action<byte[]> feed;
    readonly Action<uint?> closed;
    readonly Func<bool> canFeed;
    readonly SynchronizationContext? ui;

    public TerminalOutputPump(Action<byte[]> feed, Action<uint?> closed, Func<bool>? canFeed = null,
        TerminalOutputQueue? queue = null, SynchronizationContext? ui = null)
    {
        this.feed = feed;
        this.closed = closed;
        this.canFeed = canFeed ?? (() => true);
        this.queue = queue ?? new TerminalOutputQueue();
        this.ui = ui ?? SynchronizationContext.Current;
    }

    public void OnOutput(byte[] bytes)
    {
        // Scheduling comes first: if the queue is full, Push blocks until a drain.
        Schedule();
        if (queue.Push(bytes)) Schedule();
    }

    public void OnClosed(uint? exitStatus)
    {
        lock (gate) pendingClose = (exitStatus, false);
        Schedule();
    }

    /// The pane has gone. Whatever is queued is dropped and the core is released.
    public void Stop() => queue.Close();

    /// The screen takes output again.
    public void Wake() => Schedule();

    void Schedule()
    {
        lock (gate)
        {
            if (scheduled) return;
            scheduled = true;
        }
        if (ui is null) ThreadPool.QueueUserWorkItem(_ => Drain());
        else ui.Post(_ => Drain(), null);
    }

    void Drain()
    {
        var turns = 0;
        while (turns < SlicesPerTurn && canFeed())
        {
            var bytes = queue.Pop(SliceBytes);
            if (bytes.Length == 0) break;
            feed(bytes);
            turns++;
        }

        bool more;
        uint? finish = null;
        var finishing = false;
        lock (gate)
        {
            scheduled = false;
            more = !queue.IsEmpty;
            if (!more && pendingClose is { Delivered: false } close)
            {
                pendingClose = (close.Status, true);
                finish = close.Status;
                finishing = true;
            }
        }
        if (more)
        {
            // Waiting on the screen: Wake() comes when it drains.
            if (canFeed()) Schedule();
        }
        else if (finishing)
        {
            closed(finish);
        }
    }
}

/// The screen a pane writes to before, between and after its view: it keeps output while no
/// view is attached (a tab not shown yet), up to a limit, and hands it over when one is.
public sealed class TerminalScreenSlot : ITerminalScreen
{
    /// What a pane keeps while no view is attached. Older output goes first.
    public const int DetachedLimit = 2 << 20;

    readonly List<object> held = [];
    int heldBytes;
    ITerminalScreen? attached;

    public event EventHandler? OutputDrained;

    public ITerminalScreen? Attached => attached;

    public void Attach(ITerminalScreen screen)
    {
        if (attached is not null) attached.OutputDrained -= Forward;
        attached = screen;
        screen.OutputDrained += Forward;
        foreach (var item in held)
        {
            if (item is byte[] bytes) screen.Show(bytes); else screen.ShowText((string)item);
        }
        held.Clear();
        heldBytes = 0;
        OutputDrained?.Invoke(this, EventArgs.Empty);
    }

    public void Detach(ITerminalScreen screen)
    {
        if (!ReferenceEquals(attached, screen)) return;
        screen.OutputDrained -= Forward;
        attached = null;
    }

    void Forward(object? sender, EventArgs e) => OutputDrained?.Invoke(this, e);

    public bool CanAcceptOutput => attached?.CanAcceptOutput ?? true;

    public void Show(byte[] bytes)
    {
        if (attached is not null) { attached.Show(bytes); return; }
        Hold(bytes, bytes.Length);
    }

    public void ShowText(string text)
    {
        if (attached is not null) { attached.ShowText(text); return; }
        Hold(text, text.Length);
    }

    void Hold(object item, int size)
    {
        held.Add(item);
        heldBytes += size;
        while (heldBytes > DetachedLimit && held.Count > 1)
        {
            heldBytes -= held[0] is byte[] b ? b.Length : ((string)held[0]).Length;
            held.RemoveAt(0);
        }
    }
}
