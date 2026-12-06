using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

public enum TerminalPanelPage { Search, Snippets, History, Ai, Appearance }

/// The side panel of terminal tabs (Ctrl+Shift+.): search, snippets, history, Ask AI and
/// appearance, as `TerminalSidePanel` on the Mac. It acts on the active tab's focused pane.
/// Use it from the UI thread.
public sealed partial class TerminalSidePanel : ObservableObject
{
    readonly TerminalHub hub;

    /// The page shown, or null while the panel is hidden.
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsOpen))] private TerminalPanelPage? page;

    // Search
    [ObservableProperty] private string searchQuery = "";
    [ObservableProperty] private bool searchCaseSensitive;
    [ObservableProperty] private bool searchRegex;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SearchSummary))] private int searchIndex = -1;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SearchSummary))] private int searchTotal;
    /// Bumped by Ctrl+Shift+F to put the cursor in the field.
    [ObservableProperty] private int searchFocusRequest;

    // Snippets
    [ObservableProperty] private string snippetQuery = "";
    [ObservableProperty] private string? snippetError;
    public ObservableCollection<SnippetGroup> SnippetGroups { get; } = [];
    [ObservableProperty] private bool hasSnippets;

    // History
    [ObservableProperty] private string historyQuery = "";

    // Appearance
    [ObservableProperty] private bool fontExpanded;

    public TerminalSidePanel(TerminalHub hub) => this.hub = hub;

    public bool IsOpen => Page is not null;

    public void Toggle() => Page = Page is null ? TerminalPanelPage.Snippets : null;

    public void Show(TerminalPanelPage shown) => Page = shown;

    ITerminalPaneView? View => hub.ActivePane?.View;

    // ---- Search ----

    /// Ctrl+Shift+F in a terminal tab: the Search page, with the cursor in its field.
    public void OpenSearch()
    {
        Page = TerminalPanelPage.Search;
        SearchFocusRequest++;
    }

    public string SearchSummary =>
        SearchQuery.Length == 0 ? "" : SearchTotal == 0 ? "No matches" : $"{Math.Max(SearchIndex, 0) + 1} of {SearchTotal}";

    partial void OnSearchQueryChanged(string value) => RefreshSearch();
    partial void OnSearchCaseSensitiveChanged(bool value) => RefreshSearch();
    partial void OnSearchRegexChanged(bool value) => RefreshSearch();

    /// Runs the search again after the query or an option changed, from the first match.
    public void RefreshSearch()
    {
        var view = View;
        if (SearchQuery.Length == 0)
        {
            view?.ClearSearch();
            (SearchIndex, SearchTotal) = (-1, 0);
            return;
        }
        view?.Search(SearchQuery, SearchCaseSensitive, SearchRegex, backwards: false, incremental: true);
    }

    public void FindNext() { if (SearchQuery.Length > 0) View?.Search(SearchQuery, SearchCaseSensitive, SearchRegex, false, false); }
    public void FindPrevious() { if (SearchQuery.Length > 0) View?.Search(SearchQuery, SearchCaseSensitive, SearchRegex, true, false); }

    public void ClearSearch()
    {
        SearchQuery = "";
        View?.ClearSearch();
    }

    /// From the pane's view.
    public void SearchResultsChanged(int index, int total) => (SearchIndex, SearchTotal) = (index, total);

    // ---- Snippets ----

    partial void OnSnippetQueryChanged(string value) => ReloadSnippets();

    public void ReloadSnippets()
    {
        var all = hub.Pool.Vault.Snippets();
        HasSnippets = all.Count > 0;
        SnippetGroups.Clear();
        foreach (var group in SnippetText.Grouped(SnippetText.Filter(all, SnippetQuery))) SnippetGroups.Add(group);
    }

    public bool CanSend => hub.ActiveTab?.CanSend == true;

    public void SendSnippet(SnippetRecord snippet, bool run) => hub.Send(snippet.Script, run);

    /// Saves a new or edited snippet in the vault.
    public bool SaveSnippet(SnippetRecord snippet)
    {
        SnippetError = null;
        try
        {
            hub.Core?.SaveSnippet(snippet);
            ReloadSnippets();
            return true;
        }
        catch (Exception error)
        {
            SnippetError = error.DisplayMessage();
            return false;
        }
    }

    public void DeleteSnippet(SnippetRecord snippet)
    {
        if (snippet.Id is not { } id || snippet.ReadOnly) return;
        SnippetError = null;
        try
        {
            hub.Core?.DeleteItem(id);
            ReloadSnippets();
        }
        catch (Exception error) { SnippetError = error.DisplayMessage(); }
    }

    public static SnippetRecord DraftSnippet() => new(null, "", "", [], false, "", []);

    // ---- History ----

    /// One row of the History page: a command NetKitty sent, or one from the server's files.
    public sealed record HistoryRow(string Id, string Command, string? Subtitle, bool FromServer)
    {
        public string Preview => SnippetText.Preview(Command) + (Command.Contains('\n') ? " …" : "");
    }

    public IReadOnlyList<HistoryRow> SentRows() =>
        hub.Sent.Matching(HistoryQuery).Select(e => new HistoryRow("sent:" + e.Command, e.Command,
            $"{e.HostLabel} · {e.Date.ToLocalTime():t}", false)).ToList();

    /// The focused pane's host history, as far as it was read.
    public HostHistoryState? ServerState => hub.ActivePane is { } pane ? hub.HostHistory.State(pane.HostId) : null;

    public IReadOnlyList<HistoryRow> ServerRows() =>
        ServerState is HostHistoryState.Loaded loaded
            ? ShellHistory.Matching(loaded.Result.Entries, HistoryQuery).Select(e => new HistoryRow("server:" + e.Command,
                e.Command, e.Date?.ToLocalTime().ToString("g"), true)).ToList()
            : [];

    /// What the server bar says once the files were read.
    public string ServerSummary(int shown)
    {
        if (ServerState is not HostHistoryState.Loaded { Result: var loaded }) return "";
        if (loaded.Files.Count == 0) return loaded.Skipped.FirstOrDefault() ?? "No history file in the home folder.";
        var total = loaded.Entries.Count;
        var commands = total == 1 ? "1 command" : $"{total} commands";
        return HistoryQuery.Length == 0 ? $"{commands} from the server" : $"{shown} of {commands}";
    }

    /// Whether the focused pane has an SSH connection to read the files over.
    public bool CanLoadServerHistory => hub.ActivePane?.Connection?.Ssh?.Connection is not null;

    /// Opens an SFTP channel on the pane's connection just to read the history files, then
    /// closes it. The terminal is not touched.
    public Task LoadServerHistory()
    {
        if (hub.ActivePane is not { } pane || pane.Connection?.Ssh?.Connection is not { } ssh) return Task.CompletedTask;
        return hub.HostHistory.Load(pane.HostId, async () =>
            (IHistoryFileServer)new SftpHistoryFiles(await ssh.OpenSftp(new CancelHandle())));
    }

    public void SendHistory(HistoryRow row, bool run) => hub.Send(row.Command, run);

    // ---- Appearance ----

    /// The focused pane's host, when it has a theme of its own. Picking a theme then changes
    /// that host's theme, so the terminal on screen always takes the pick.
    public HostRecord? ThemedHost =>
        hub.ActivePane is { } pane && hub.Pool.Vault.Host(pane.HostId) is { } host && host.TerminalThemeId() is not null ? host : null;

    public string SelectedThemeId => ThemedHost?.TerminalThemeId() ?? hub.Settings.ThemeId;

    public void PickTheme(string id)
    {
        if (ThemedHost is { } host)
        {
            // Match System on a host means "as in Settings".
            hub.SaveHost(host.WithTerminalThemeId(id == TerminalTheme.SystemId ? null : id));
        }
        else hub.Settings.ThemeId = id;
        OnPropertyChanged(nameof(SelectedThemeId));
        hub.ThemeChanged();
    }

    public void UseDefaultTheme()
    {
        if (ThemedHost is not { } host) return;
        hub.SaveHost(host.WithTerminalThemeId(null));
        OnPropertyChanged(nameof(SelectedThemeId));
        OnPropertyChanged(nameof(ThemedHost));
        hub.ThemeChanged();
    }

    public string FontSummary => $"{TerminalSettings.FontTitle(hub.Settings.FontName)} · {(int)hub.Settings.FontSize}";

    /// The active tab or its focused pane changed: pages that follow it refresh.
    public void ActivePaneChanged()
    {
        OnPropertyChanged(nameof(ThemedHost));
        OnPropertyChanged(nameof(SelectedThemeId));
        OnPropertyChanged(nameof(ServerState));
        OnPropertyChanged(nameof(CanSend));
        OnPropertyChanged(nameof(CanLoadServerHistory));
        hub.AskAI.TerminalChanged();
        if (Page == TerminalPanelPage.Search) RefreshSearch();
    }
}
