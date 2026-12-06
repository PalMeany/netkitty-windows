using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace NetKitty.Logic.Sftp;

public enum TransferDirection { Upload, Download, Copy }
public enum TransferState { Queued, Running, Finished, Cancelled, Failed }

/// One upload, download, or copy, as `TransferItem` on the Mac, with a place in a queue.
public sealed partial class TransferItem : ObservableObject
{
    public Guid Id { get; } = Guid.NewGuid();
    /// The name it lands under, from a server maybe: show `DisplayName`.
    public string Name { get; }
    public string DisplayName => UntrustedText.Visible(Name);
    public TransferDirection Direction { get; }
    /// The sources it reads and writes, so that closing a pane stops what uses it.
    public IReadOnlyList<IFileSource> Parties { get; }

    [ObservableProperty] private ulong done;
    [ObservableProperty] private ulong? total;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive), nameof(IsRunning), nameof(IsFinished), nameof(IsCancelled), nameof(IsFailed), nameof(StatusText))]
    private TransferState state = TransferState.Queued;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string? error;

    readonly CancellationTokenSource cancellation = new();
    public CancellationToken Token => cancellation.Token;
    /// Set by `Cancel`. A copy between hosts is two calls, and the second must not start
    /// after it.
    public bool CancelRequested { get; private set; }

    public TransferItem(string name, TransferDirection direction, params IFileSource[] parties)
    {
        Name = name;
        Direction = direction;
        Parties = parties;
    }

    public bool IsActive => State is TransferState.Queued or TransferState.Running;
    public bool IsRunning => State == TransferState.Running;
    public bool IsFinished => State == TransferState.Finished;
    public bool IsCancelled => State == TransferState.Cancelled;
    public bool IsFailed => State == TransferState.Failed;

    /// 0 to 1, or null while the size is unknown.
    public double? Fraction => Total is > 0 ? Math.Min(1, (double)Done / Total.Value) : null;
    /// For a progress bar: 0 to 100.
    public double Percent => (Fraction ?? 0) * 100;
    public bool IsIndeterminate => IsRunning && Fraction is null;

    public string StatusText => State switch
    {
        TransferState.Queued => "Waiting",
        TransferState.Running => Fraction is { } f ? $"{(int)(f * 100)}%" : "",
        TransferState.Finished => "Done",
        TransferState.Cancelled => "Cancelled",
        _ => Error ?? "Failed",
    };

    partial void OnDoneChanged(ulong value) => Changed();
    partial void OnTotalChanged(ulong? value) => Changed();

    void Changed()
    {
        OnPropertyChanged(nameof(Fraction));
        OnPropertyChanged(nameof(Percent));
        OnPropertyChanged(nameof(IsIndeterminate));
        OnPropertyChanged(nameof(StatusText));
    }

    /// Throttled progress can arrive after the end, and must not move a finished bar.
    public void Update(ulong done, ulong? total)
    {
        if (State != TransferState.Running) return;
        Done = done;
        Total = total;
    }

    internal void Start() => State = TransferState.Running;

    internal void Finish(TransferState state, string? error = null)
    {
        Error = error;
        State = state;
    }

    public void Cancel()
    {
        if (!IsActive) return;
        CancelRequested = true;
        cancellation.Cancel();
        // One that never started is done with now; a running one ends when its call does.
        if (State == TransferState.Queued) Finish(TransferState.Cancelled);
    }
}

/// The SFTP tab's transfers, newest first. A few run at once; the rest wait their turn,
/// and any of them can be cancelled, waiting or running.
public sealed partial class TransferQueue : ObservableObject
{
    public ObservableCollection<TransferItem> Items { get; } = new();
    /// How many run at once.
    public int MaxConcurrent { get; set; } = 2;

    [ObservableProperty] private bool hasItems;
    [ObservableProperty] private int activeCount;

    readonly UiDispatcher ui;
    readonly object gate = new();
    readonly Queue<Pending> waiting = new();
    int running;

    sealed record Pending(TransferItem Item, Func<TransferProgress, CancellationToken, Task<ulong>> Job, TaskCompletionSource Done);

    public TransferQueue(UiDispatcher? ui = null) => this.ui = ui ?? new UiDispatcher();

    /// Adds a transfer. The task ends when it has finished, failed or been cancelled; it
    /// never throws, as the item says how it went.
    public Task Enqueue(TransferItem item, Func<TransferProgress, CancellationToken, Task<ulong>> job)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Items.Insert(0, item);
        HasItems = true;
        Recount();
        lock (gate) waiting.Enqueue(new Pending(item, job, done));
        Pump();
        return done.Task;
    }

    void Pump()
    {
        var start = new List<Pending>();
        lock (gate)
        {
            while (running < Math.Max(1, MaxConcurrent) && waiting.Count > 0)
            {
                var next = waiting.Dequeue();
                if (next.Item.CancelRequested)
                {
                    next.Done.TrySetResult();
                    continue;
                }
                running++;
                start.Add(next);
            }
        }
        foreach (var pending in start) _ = Run(pending);
    }

    async Task Run(Pending pending)
    {
        var item = pending.Item;
        try
        {
            item.Start();
            var relay = new ProgressRelay(item, ui);
            var bytes = await pending.Job(relay.Report, item.Token);
            item.Update(bytes, bytes);
            item.Finish(item.CancelRequested ? TransferState.Cancelled : TransferState.Finished);
        }
        catch (Exception error)
        {
            if (item.CancelRequested || SftpErrors.IsUserChoice(error)) item.Finish(TransferState.Cancelled);
            else item.Finish(TransferState.Failed, SftpErrors.Message(error));
        }
        finally
        {
            lock (gate) running--;
            ui.Post(Recount);
            pending.Done.TrySetResult();
            Pump();
        }
    }

    void Recount() => ActiveCount = Items.Count(item => item.IsActive);

    public void ClearFinished()
    {
        foreach (var item in Items.Where(item => !item.IsActive).ToList()) Items.Remove(item);
        HasItems = Items.Count > 0;
        Recount();
    }

    public void CancelAll()
    {
        foreach (var item in Items.ToList()) item.Cancel();
        Recount();
    }

    /// Stops whatever reads or writes `source`, as when its pane closes.
    public void CancelUsing(IFileSource source)
    {
        foreach (var item in Items.Where(item => item.IsActive && item.Parties.Contains(source)).ToList()) item.Cancel();
        Recount();
    }

    /// Progress arrives on a core thread, far more often than the UI needs it: at most one
    /// update every 50 ms reaches the item, on the UI thread.
    sealed class ProgressRelay(TransferItem item, UiDispatcher ui)
    {
        readonly object gate = new();
        bool scheduled;
        (ulong Done, ulong? Total) latest;

        public void Report(ulong done, ulong? total)
        {
            lock (gate)
            {
                latest = (done, total);
                if (scheduled) return;
                scheduled = true;
            }
            _ = Task.Delay(50).ContinueWith(_ => ui.Post(() =>
            {
                (ulong Done, ulong? Total) value;
                lock (gate)
                {
                    value = latest;
                    scheduled = false;
                }
                item.Update(value.Done, value.Total);
            }), TaskScheduler.Default);
        }
    }
}
