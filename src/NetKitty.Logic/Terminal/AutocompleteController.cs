using NetKitty.Core.Ffi;
using NetKitty.Logic.AI;

namespace NetKitty.Logic.Terminal;

/// What the cursor's line shows, as the terminal page reads it back.
public sealed record LineReading(string Before, string After, bool AlternateScreen);

/// The terminal page as autocomplete sees it: it reads the cursor's line and draws the
/// suggestions under the cursor. TerminalWebView in the app.
public interface IAutocompletePage
{
    Task<LineReading?> ReadLine();
    void ShowSuggestions(IReadOnlyList<AutocompleteSuggestion> suggestions, int selected, bool aiPending);
    void HideSuggestions();
}

/// Command autocomplete for one pane, as `AutocompleteController` on the Mac: reads the
/// command typed at the prompt back from the screen, asks `Autocomplete` how it may go on,
/// and has the page show that under the cursor.
///
/// Keys reach the shell as they always do. Only Tab, → and Esc are held back by the page
/// while suggestions show; nothing is typed until one is accepted, and accepting types only
/// what comes after the cursor. What is typed is never stored: the line is read from the
/// screen, so a password typed at a silent prompt is never seen.
public sealed class AutocompleteController : IDisposable
{
    /// After a key, the shell's echo may take a while: look again a few times.
    public static readonly int[] RefreshDelays = [40, 160, 450, 1000];

    readonly TerminalSessionModel pane;
    readonly TerminalHub hub;
    readonly IAutocompletePage page;
    readonly AutocompleteSuggester suggester;
    readonly SynchronizationContext? ui = SynchronizationContext.Current;
    CancellationTokenSource? refreshes;
    CancellationTokenSource? asking;
    int generation;
    string? lastInput;
    string? dismissedInput;
    bool askedForHistory;

    public IReadOnlyList<AutocompleteSuggestion> Suggestions { get; private set; } = [];
    public int Selected { get; private set; }
    public bool IsVisible => Suggestions.Count > 0;

    public AutocompleteController(TerminalSessionModel pane, TerminalHub hub, IAutocompletePage page,
        AutocompleteSuggester? suggester = null)
    {
        this.pane = pane;
        this.hub = hub;
        this.page = page;
        this.suggester = suggester ?? new AutocompleteSuggester(OpenSftp, new AIForAutocomplete(hub));
    }

    bool IsOn => hub.Autocomplete.Enabled;

    /// The shell said where it is (OSC 7).
    public void DirectoryReported(string osc7)
    {
        if (PromptLine.DirectoryFromOsc7(osc7) is { } directory) suggester.ReportedDirectory = directory;
    }

    /// What the page sent to the shell: a key, a paste, or a snippet.
    public async void Typed(string data)
    {
        if (!IsOn) return;
        if (data is "\r" or "\n")
        {
            // Return: the command on screen is the one that runs. Read before the echo moves on.
            var reading = await Read();
            if (reading is not null && reading.Input.Trim().Length > 0) suggester.Commands.Record(reading.Input);
            dismissedInput = null;
            Hide();
            return;
        }
        if (data is "\u001b" or "\u0003")
        {
            Hide();
            return;
        }
        ScheduleRefresh();
    }

    /// Tab or → on the page while suggestions show, or a click on one.
    public void Accept(int index)
    {
        if (index < 0 || index >= Suggestions.Count) return;
        var insertion = Suggestions[index].Insertion;
        Hide();
        if (insertion.Length == 0 || insertion.Any(c => c < 0x20 || c == 0x7F)) return;
        pane.SendText(insertion);
        ScheduleRefresh();
    }

    public void AcceptSelected() => Accept(Selected);

    /// Esc: these suggestions go until the line changes.
    public void Dismiss()
    {
        dismissedInput = lastInput;
        Hide();
    }

    public void Hide()
    {
        generation++;
        asking?.Cancel();
        refreshes?.Cancel();
        if (Suggestions.Count > 0) page.HideSuggestions();
        Suggestions = [];
        Selected = 0;
    }

    void ScheduleRefresh()
    {
        refreshes?.Cancel();
        var stop = new CancellationTokenSource();
        refreshes = stop;
        foreach (var delay in RefreshDelays)
        {
            _ = Task.Delay(delay, stop.Token).ContinueWith(t =>
            {
                if (t.IsCanceled) return;
                Post(() => { if (!stop.IsCancellationRequested) _ = Refresh(); });
            }, TaskScheduler.Default);
        }
    }

    void Post(Action action)
    {
        if (ui is null) action(); else ui.Post(_ => action(), null);
    }

    async Task<PromptReading?> Read()
    {
        var line = await page.ReadLine();
        if (line is null || line.AlternateScreen) return null;
        return PromptLine.Read(line.Before, line.After);
    }

    /// Looks at the line now and shows what fits.
    public async Task Refresh()
    {
        if (!IsOn || !pane.IsLive)
        {
            lastInput = null;
            Hide();
            return;
        }
        var reading = await Read();
        if (reading is null || reading.Input.Trim().Length == 0)
        {
            lastInput = null;
            Hide();
            return;
        }
        if (reading.Input == lastInput && IsVisible) return;
        lastInput = reading.Input;
        if (reading.Input == dismissedInput)
        {
            Hide();
            return;
        }
        dismissedInput = null;
        LoadHistoryIfWanted();
        var current = ++generation;
        IReadOnlyList<AutocompleteSuggestion> found;
        try { found = await suggester.SuggestAsync(reading, HostHistory()); }
        catch (Exception) { found = []; }
        if (current != generation) return;
        Show(found, aiPending: AIWanted);
        if (AIWanted) await AskAI(reading, found, current);
    }

    bool AIWanted => hub.Autocomplete.UseAI && hub.AI.IsConfigured;

    async Task AskAI(PromptReading reading, IReadOnlyList<AutocompleteSuggestion> found, int current)
    {
        asking?.Cancel();
        var stop = new CancellationTokenSource();
        asking = stop;
        AutocompleteSuggestion? suggestion = null;
        try { suggestion = await suggester.AskAIAsync(reading, found, null, stop.Token); }
        catch (Exception) { /* no AI line this time */ }
        if (current != generation || stop.IsCancellationRequested) return;
        Show(suggestion is null ? found : found.Append(suggestion).Take(Autocomplete.Limit + 1).ToList(), aiPending: false);
    }

    void Show(IReadOnlyList<AutocompleteSuggestion> found, bool aiPending)
    {
        Suggestions = found;
        Selected = Math.Min(Selected, Math.Max(0, found.Count - 1));
        if (found.Count > 0 || aiPending) page.ShowSuggestions(found, Selected, aiPending);
        else page.HideSuggestions();
    }

    IEnumerable<string> HostHistory() =>
        hub.Autocomplete.UseServerHistory && hub.HostHistory.State(pane.HostId) is HostHistoryState.Loaded loaded
            ? loaded.Result.Entries.Select(e => e.Command)
            : [];

    /// The host's history files, read once over SFTP when Settings allow it.
    void LoadHistoryIfWanted()
    {
        if (askedForHistory || !hub.Autocomplete.UseServerHistory || hub.HostHistory.State(pane.HostId) is not null) return;
        if (pane.Connection?.Ssh?.Connection is not { } ssh) return;
        askedForHistory = true;
        _ = hub.HostHistory.Load(pane.HostId, async () =>
            (IHistoryFileServer)new SftpHistoryFiles(await ssh.OpenSftp(new CancelHandle())));
    }

    /// A channel for listing folders. The suggester keeps it, and drops it on an error.
    async Task<ISftpSession?> OpenSftp()
    {
        if (pane.Connection?.Ssh?.Connection is not { } ssh) return null;
        try { return await ssh.OpenSftp(new CancelHandle()); }
        catch (Exception) { return null; }
    }

    public void Dispose()
    {
        Hide();
        suggester.Dispose();
    }

    /// The AI line for autocomplete: the model in Settings → AI, when Settings allow it.
    sealed class AIForAutocomplete(TerminalHub hub) : IAutocompleteAI
    {
        public bool IsConfigured => hub.Autocomplete.UseAI && hub.AI.IsConfigured;

        public async Task<string?> CompleteLineAsync(string line, string? os, CancellationToken cancellation)
        {
            var reply = await hub.AI.Completion(line, os, cancellation);
            return reply is null ? null : AIPrompts.CleanCommand(reply);
        }
    }
}
