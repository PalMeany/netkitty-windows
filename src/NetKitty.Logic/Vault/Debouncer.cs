namespace NetKitty.Logic.Vault;

/// Runs an action once typing pauses: each `Schedule` replaces the last one. The action runs
/// on the synchronization context `Schedule` was called on (the UI thread in the app), or on
/// the thread pool where there is none (tests).
public sealed class Debouncer(TimeSpan delay)
{
    /// How long inspectors wait after the last change before saving, as on the Mac.
    public static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(600);

    CancellationTokenSource? pending;

    public bool IsPending => pending is not null;

    public void Schedule(Action action)
    {
        pending?.Cancel();
        var mine = new CancellationTokenSource();
        pending = mine;
        var context = SynchronizationContext.Current;
        _ = Task.Delay(delay, mine.Token).ContinueWith(task =>
        {
            if (task.IsCanceled) return;
            void Run(object? _)
            {
                if (mine.IsCancellationRequested || !ReferenceEquals(pending, mine)) return;
                try { action(); }
                finally { if (ReferenceEquals(pending, mine)) pending = null; }
            }
            if (context is null) Run(null);
            else context.Post(Run, null);
        }, TaskScheduler.Default);
    }

    public void Cancel()
    {
        pending?.Cancel();
        pending = null;
    }
}
