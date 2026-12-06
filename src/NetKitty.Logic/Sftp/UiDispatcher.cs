namespace NetKitty.Logic.Sftp;

/// Runs work on the thread that made the model: the UI thread in the app, inline in tests.
/// Core callbacks (progress, prompts) arrive on core threads and come through here.
public sealed class UiDispatcher
{
    readonly SynchronizationContext? context;

    public UiDispatcher(SynchronizationContext? context = null) =>
        this.context = context ?? SynchronizationContext.Current;

    public static UiDispatcher Inline { get; } = new(new InlineContext());

    public void Post(Action action)
    {
        if (context is null || context is InlineContext || SynchronizationContext.Current == context) action();
        else context.Post(_ => action(), null);
    }

    sealed class InlineContext : SynchronizationContext;
}
