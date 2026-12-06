using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;
using NetKitty.Logic.AI;
using NetKitty.Logic.Workspace;

namespace NetKitty.Logic.Terminal;

/// Everything terminal tabs share across the app, as the terminal half of `SessionManager`
/// on the Mac: settings, the side panel, what was sent, saved workspaces, session logs, Ask
/// AI and multiplayer. AppModel makes one (`AppModel.Terminal`). Use it from the UI thread.
public sealed partial class TerminalHub : ObservableObject
{
    public ConnectionPool Pool { get; }
    public TerminalEnvironment Environment { get; }
    public TerminalSettings Settings => Environment.Settings;
    public AutocompleteSettings Autocomplete { get; }
    public SessionLogSettings SessionLogs { get; }
    public AIAssistant AI { get; }
    /// The Logs section's record of connections: the app's (`AppModel.History`), or one in
    /// memory.
    public NetKitty.Logic.Vault.ConnectionHistory History { get; }
    /// What the side panel and snippets sent to terminals, newest first. This run only.
    public CommandHistory Sent { get; } = new();
    public HostHistoryCache HostHistory { get; } = new();
    public WorkspaceStore Workspaces { get; }
    public MultiplayerCenter Multiplayer { get; }
    public TerminalSidePanel Panel { get; }
    /// The side panel's Ask AI page.
    public AskAIModel AskAI { get; }

    readonly Func<NetKittyCore?> core;
    readonly SynchronizationContext? ui = SynchronizationContext.Current;

    /// The tab on screen, if it is a terminal tab. The app sets it from its tab strip.
    public Func<TerminalTabModel?> ActiveTabProvider { get; set; } = () => null;
    /// Shows a new tab in the tab strip. The app sets it.
    public Action<TerminalTabModel>? ShowTab { get; set; }

    /// A terminal tab by its own ID or its tab strip item's, for drops. The app sets it.
    public Func<Guid, TerminalTabModel?> FindTab { get; set; } = _ => null;
    /// Takes a tab out of the strip without ending its panes (they moved). The app sets it.
    public Action<TerminalTabModel>? RemoveTab { get; set; }

    /// A shortcut the terminal took for the app (`shortcut` from the page), for the shell's
    /// own commands: new tab, close tab, palette, jump, settings, tabs 1–9.
    public event Action<string>? AppShortcut;

    /// Edit host on the connecting screen: the shell opens the host's inspector.
    public event Action<string>? EditHostRequested;

    public void RequestEditHost(string hostId) => EditHostRequested?.Invoke(hostId);

    /// The theme changed for some host or for all: views redraw.
    public event Action? ThemesChanged;

    public TerminalHub(ConnectionPool pool, TerminalEnvironment environment, SecretStore secrets, Func<NetKittyCore?> core,
        HttpClient? http = null, NetKitty.Logic.Vault.ConnectionHistory? history = null)
    {
        Pool = pool;
        Environment = environment;
        this.core = core;
        pool.Settings = environment.Settings;
        Autocomplete = new AutocompleteSettings(environment.Preferences);
        SessionLogs = new SessionLogSettings(environment.Preferences, environment.DataDirectory);
        AI = new AIAssistant(environment.Preferences, secrets, http);
        History = history ?? new NetKitty.Logic.Vault.ConnectionHistory(null);
        pool.History = new ConnectionHistoryAttempts(History);
        Workspaces = new WorkspaceStore(environment.DataDirectory, environment.Preferences);
        Multiplayer = new MultiplayerCenter(Post);
        Panel = new TerminalSidePanel(this);
        AskAI = new AskAIModel(AI, new ActivePaneForAI(this));
        pool.PaneStarting += StartLogIfAsked;
    }

    public NetKittyCore? Core => core();

    void Post(Action action)
    {
        if (ui is null || SynchronizationContext.Current == ui) action();
        else ui.Post(_ => action(), null);
    }

    public TerminalTabModel? ActiveTab => ActiveTabProvider();
    public TerminalSessionModel? ActivePane => ActiveTab?.Focused;

    /// The app's shortcut, passed on from a terminal page.
    public void RaiseAppShortcut(string name) => AppShortcut?.Invoke(name);

    // ---- Opening ----

    /// A terminal tab on a host, a serial host or a quick connect, connecting at once.
    /// A snippet run on this host wins over the host's own startup snippet.
    public TerminalTabModel OpenTerminal(string hostId, string label, byte[]? startupInput = null)
    {
        var tab = Pool.Open(hostId, label);
        if (startupInput is not null) tab.Focused.StartupInput = startupInput;
        ShowTab?.Invoke(tab);
        tab.Start();
        return tab;
    }

    public TerminalTabModel OpenTerminal(HostRecord host) => OpenTerminal(host.Id ?? "", host.Label);

    /// Runs a snippet on each host, in a tab of its own, once the shell is up. Every tab asks
    /// for whatever its host needs, as a normal connection does.
    public void RunSnippet(SnippetRecord snippet, IReadOnlyList<string>? hostIds = null)
    {
        var hosts = Pool.Vault.Hosts();
        var targets = SnippetText.LiveTargets(hostIds ?? snippet.TargetHostIds ?? [], hosts);
        var bytes = SnippetText.Bytes(snippet.Script, run: true);
        foreach (var id in targets)
        {
            var host = hosts.First(h => h.Id == id);
            OpenTerminal(id, host.Label, bytes);
        }
        if (targets.Count > 0)
        {
            var first = hosts.First(h => h.Id == targets[0]).Label;
            Sent.Record(snippet.Script, targets.Count > 1 ? $"{first} +{targets.Count - 1}" : first);
        }
    }

    /// Runs a script on hosts, each in a tab of its own, once the shell is up: the Snippets
    /// screen's Run.
    public void RunScript(string script, IReadOnlyList<HostRecord> hosts)
    {
        var bytes = SnippetText.Bytes(script, run: true);
        foreach (var host in hosts) OpenTerminal(host.Id ?? "", host.Label, bytes);
        if (hosts.Count > 0) Sent.Record(script, hosts.Count > 1 ? $"{hosts[0].Label} +{hosts.Count - 1}" : hosts[0].Label);
    }

    /// Pastes or runs text in the active terminal, and remembers it.
    public void Send(string script, bool run)
    {
        if (ActiveTab is not { CanSend: true } tab) return;
        tab.Send(SnippetText.Bytes(script, run));
        Sent.Record(script, tab.Title);
        tab.Focused.View?.FocusTerminal();
    }

    // ---- Workspaces ----

    /// Ctrl+Shift+S: saves the tab's layout under a name. Returns why it could not.
    public string? SaveWorkspace(TerminalTabModel tab, string name)
    {
        var saved = Workspaces.Save(name, tab.WorkspaceTree());
        if (saved is null) return Workspaces.LastError ?? "The workspace could not be saved.";
        tab.CustomTitle = saved.Name;
        return null;
    }

    /// Opens a saved workspace as one tab. Hosts deleted since are left out, with a note.
    public TerminalTabModel? OpenWorkspace(SavedWorkspace workspace)
    {
        var made = new Dictionary<Guid, TerminalSessionModel>();
        var tab = new SavedTab(workspace.Root, workspace.Name);
        var (layout, dropped) = tab.Restore(HostExists, pane =>
        {
            var label = Pool.Vault.Host(pane.HostId)?.Label ?? Pool.Vault.SerialHost(pane.HostId)?.Label;
            if (label is null) return null;
            var model = Pool.NewPane(pane.HostId, label);
            made[model.Id] = model;
            return model.Id;
        });
        if (layout is null)
        {
            foreach (var pane in made.Values) pane.Close();
            return null;
        }
        var opened = new TerminalTabModel(Pool, layout, layout.Panes.Select(id => made[id]))
        {
            CustomTitle = workspace.Name,
            Note = SavedWorkspace.DroppedNote(dropped),
        };
        ShowTab?.Invoke(opened);
        opened.Start();
        return opened;
    }

    bool HostExists(string hostId) => Pool.Vault.Host(hostId) is not null || Pool.Vault.SerialHost(hostId) is not null;

    /// What reopens at the next launch, when Settings asks for it.
    public void RecordOpenTabs(IEnumerable<TerminalTabModel> tabs, TerminalTabModel? selected) =>
        Workspaces.RecordOpenTabs(OpenTabs.Snapshot(tabs, t => t.Snapshot(), t => ReferenceEquals(t, selected)));

    /// Reopens what was open at the last quit, once, at the first unlock.
    public void ReopenTabs()
    {
        if (Workspaces.OpenTabsToRestore() is not { } open) return;
        foreach (var saved in open.Tabs) OpenSaved(saved);
    }

    /// A tab as it was saved (reopened, or duplicated), connecting at once. Hosts deleted since
    /// are left out, with a note; null when none is left.
    public TerminalTabModel? OpenSaved(SavedTab saved)
    {
        var made = new Dictionary<Guid, TerminalSessionModel>();
        var (layout, dropped) = saved.Restore(HostExists, pane =>
        {
            var label = Pool.Vault.Host(pane.HostId)?.Label ?? Pool.Vault.SerialHost(pane.HostId)?.Label;
            if (label is null) return null;
            var model = Pool.NewPane(pane.HostId, label);
            made[model.Id] = model;
            return model.Id;
        });
        if (layout is null)
        {
            foreach (var pane in made.Values) pane.Close();
            return null;
        }
        var tab = new TerminalTabModel(Pool, layout, layout.Panes.Select(id => made[id]))
        {
            CustomTitle = saved.Title,
            Note = SavedWorkspace.DroppedNote(dropped),
        };
        ShowTab?.Invoke(tab);
        tab.Start();
        return tab;
    }

    /// Ctrl+S on a terminal tab: its view asks for a name and calls `SaveWorkspace`.
    public event Action<TerminalTabModel>? SaveWorkspaceRequested;

    public void RequestSaveWorkspace(TerminalTabModel tab) => SaveWorkspaceRequested?.Invoke(tab);

    // ---- Multiplayer ----

    /// Watches a shared session in a tab of its own. Returns why it can't, or null.
    public string? JoinShared(MultiplayerTarget target)
    {
        MultiplayerViewer viewer;
        try { viewer = Multiplayer.MakeViewer(target); }
        catch (Exception error) { return MultiplayerText.Failure(error); }
        var pane = Pool.NewPane("shared:" + Guid.NewGuid(), "Shared session");
        pane.Watch(viewer);
        Multiplayer.ViewerPanes.Add(pane.Id);
        pane.Closed += () => Multiplayer.ViewerPanes.Remove(pane.Id);
        var tab = new TerminalTabModel(Pool, pane);
        ShowTab?.Invoke(tab);
        _ = pane.Start();
        return pane.Failure;
    }

    /// The Join a Session sheet's model.
    public JoinSessionModel MakeJoin() => new(Multiplayer, JoinShared);

    /// Shares a pane's terminal with the settings from the Share sheet. Its output and size
    /// go to the share; viewers allowed to type reach its shell.
    public async Task<MultiplayerShare> StartSharing(TerminalSessionModel pane, ShareSettings settings)
    {
        var share = Multiplayer.MakeShare(pane.Id, pane.Title);
        share.WriteToShell = pane.Send;
        share.CurrentSize = () => pane.Size;
        Action<byte[]> output = bytes => share.TerminalOutput(bytes);
        Action<int, int> resized = share.TerminalResized;
        Action closed = () => share.Stop("The terminal was closed.");
        pane.OutputTapped += output;
        pane.SizeTapped += resized;
        pane.Closed += closed;
        share.OnFinished = () =>
        {
            pane.OutputTapped -= output;
            pane.SizeTapped -= resized;
            pane.Closed -= closed;
        };
        if (Multiplayer.Backend is not { } backend) throw new CoreException.NotSignedIn();
        await share.Start(backend, settings);
        return share;
    }

    // ---- Session logs ----

    void StartLogIfAsked(TerminalSessionModel pane)
    {
        if (pane.IsRecording) return;
        if (!SessionLogs.RecordsAtStart(Pool.Vault.Host(pane.HostId), isLocal: false)) return;
        pane.StartRecording(SessionLogs.MakeRecorder(pane.HostLabel));
    }

    /// Start or Stop Recording Output on the focused pane.
    public void ToggleRecording(TerminalSessionModel pane)
    {
        if (pane.IsRecording) pane.StopRecording();
        else pane.StartRecording(SessionLogs.MakeRecorder(pane.HostLabel));
    }

    // ---- Hosts ----

    /// Saves a host the terminal changed, such as its theme.
    public void SaveHost(HostRecord host)
    {
        try { Core?.SaveHost(host); }
        catch (Exception) { /* read-only or locked: the pick stays as it was */ }
    }

    /// The theme a pane draws with: its host's own, or the one in Settings.
    public TerminalTheme Theme(TerminalSessionModel pane, bool darkAppearance) =>
        Settings.Theme(darkAppearance, Pool.Vault.Host(pane.HostId)?.TerminalThemeId());

    public void ThemeChanged() => ThemesChanged?.Invoke();

    /// Replaces a changed host key after the user compared both, and connects again.
    public string? ReplaceKeyAndReconnect(TerminalSessionModel pane)
    {
        try
        {
            pane.Connection?.ReplaceKeyAndReconnect(key => Core?.ReplaceKnownHost(key));
            _ = pane.Start();
            return null;
        }
        catch (Exception error)
        {
            return error.DisplayMessage();
        }
    }

    /// Tabs closed: every pane on them ends.
    public void TabClosed(TerminalTabModel tab)
    {
        foreach (var pane in tab.Panes.ToList())
        {
            Multiplayer.ShareFor(pane.Id)?.Stop("The terminal was closed.");
        }
        tab.CloseAll();
    }
}
