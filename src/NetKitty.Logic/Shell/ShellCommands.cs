namespace NetKitty.Logic.Shell;

/// Where a shortcut or a palette command goes. The shell registers the tab and window
/// commands; other areas register theirs (the vault area New host, the terminal area Find,
/// Split, Copy…) with `Register`, and the terminal view sends app keys here with
/// `TryHandle`, so nobody has to edit the main window to add a command.
public sealed class ShellCommands
{
    sealed record Handler(Action<int> Run, Func<bool>? CanRun);

    readonly Dictionary<ShortcutAction, List<Handler>> handlers = new();

    /// Adds a handler. The newest one that can run wins, so a view that is showing can take
    /// an action over a general one. Dispose the result to remove it. `run` gets the index of
    /// the key in the action's family (Ctrl+3 is 2), or 0.
    public IDisposable Register(ShortcutAction action, Action<int> run, Func<bool>? canRun = null)
    {
        var handler = new Handler(run, canRun);
        if (!handlers.TryGetValue(action, out var list)) handlers[action] = list = new();
        list.Add(handler);
        return new Registration(() => list.Remove(handler));
    }

    public IDisposable Register(ShortcutAction action, Action run, Func<bool>? canRun = null) =>
        Register(action, _ => run(), canRun);

    Handler? Find(ShortcutAction action) =>
        handlers.TryGetValue(action, out var list)
            ? list.LastOrDefault(h => h.CanRun?.Invoke() ?? true)
            : null;

    public bool CanPerform(ShortcutAction action) => Find(action) is not null;

    /// Runs the action. False when nothing can take it now.
    public bool Perform(ShortcutAction action, int index = 0)
    {
        if (Find(action) is not { } handler) return false;
        handler.Run(index);
        Performed?.Invoke(action);
        return true;
    }

    /// A key press: true when it was an app shortcut that something took, and the key must
    /// not reach anything else.
    public bool TryHandle(KeyCombo combo, bool inTerminal) =>
        Shortcuts.Match(combo, inTerminal) is { } match && Perform(match.Action, match.Index);

    /// After every command, for the auto-lock's activity mark.
    public event Action<ShortcutAction>? Performed;

    sealed class Registration(Action remove) : IDisposable
    {
        Action? remove = remove;
        public void Dispose()
        {
            remove?.Invoke();
            remove = null;
        }
    }
}
