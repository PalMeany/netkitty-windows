using System.Collections.Specialized;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Settings;
using NetKitty.Logic.Shell;
using NetKitty.Logic.Sftp;
using NetKitty.Logic.Terminal;
using NetKitty.Logic.Workspace;

namespace NetKitty.Logic.App;

/// The terminal area's part of the app model. Owner: terminal.
public sealed partial class AppModel
{
    TerminalHub? terminal;
    CancellationTokenSource? recordDelay;
    /// Terminal tabs closed this run, newest last, for Reopen Closed Tab.
    readonly List<SavedTab> closedTerminalTabs = [];

    /// Terminal tabs' shared state. Made on first use, on the UI thread.
    public TerminalHub Terminal => terminal ??= MakeTerminal();

    partial void InitTerminal()
    {
        Palette.OpenHost = host => Terminal.OpenTerminal(host);
        RegisterTerminalCommands();
        Adopted += core =>
        {
            Pool.Core = core;
            if (terminal is not null) terminal.Multiplayer.Backend = new CoreMultiplayerBackend(core);
            SftpConnector ??= new PoolSftpConnector(Pool, () => Core is { } c ? new CoreSftpConnector(c, Sftp.Prompts, Sftp.Prompts) : null);
        };
        // Last run's tabs come back at the first unlock, when Settings asks for it.
        Unlocked += () =>
        {
            if (reopenedTerminalTabs) return;
            reopenedTerminalTabs = true;
            if (Terminal.Workspaces.ReopenTabs) Terminal.ReopenTabs();
        };
        // Sharing ends when the vault locks or the account leaves this device.
        Locking += () => terminal?.Multiplayer.StopAll("NetKitty locked.");
        SignedOut += _ => terminal?.Multiplayer.StopAll("You signed out.");
        VaultRemoved += () =>
        {
            foreach (var item in Tabs.Items.Where(i => i.Content is TerminalTabModel).ToList()) Tabs.Items.Remove(item);
        };
        Tabs.TabClosed += item =>
        {
            if (item.Content is TerminalTabModel tab && tab.Panes.Count > 0 && tab.Snapshot() is { } saved)
            {
                closedTerminalTabs.Add(saved);
                if (closedTerminalTabs.Count > 20) closedTerminalTabs.RemoveAt(0);
            }
        };
    }

    bool reopenedTerminalTabs;

    TerminalHub MakeTerminal()
    {
        var environment = new TerminalEnvironment(Environment.DataDirectory, new AppPreferences(Preferences));
        TerminalEnvironment.Shared = environment;
        var hub = new TerminalHub(Pool, environment, Environment.SecretStore, () => Core, history: History)
        {
            ActiveTabProvider = () => Tabs.Selected?.Content as TerminalTabModel,
            ShowTab = ShowTerminalTab,
            FindTab = id => Tabs.Items.Select(i => i.Content as TerminalTabModel)
                .FirstOrDefault(t => t is not null && (t.Id == id || Tabs.Items.Any(i => i.Id == id && ReferenceEquals(i.Content, t)))),
            RemoveTab = tab =>
            {
                foreach (var item in Tabs.Items.Where(i => ReferenceEquals(i.Content, tab)).ToList()) Tabs.Items.Remove(item);
            },
        };
        if (Core is { } core) hub.Multiplayer.Backend = new CoreMultiplayerBackend(core);
        hub.AppShortcut += name => { if (name == "settings-ai") SettingsRequested?.Invoke(SettingsPage.AI); };
        Tabs.Items.CollectionChanged += TerminalTabsChanged;
        Tabs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(SessionTabs.Selected)) return;
            hub.Panel.ActivePaneChanged();
            ScheduleRecordTabs();
        };
        return hub;
    }

    /// The vault area's hooks into the terminal. The app calls this once at startup (the
    /// hooks are static, so tests of other areas see them unset).
    public void SetTerminalVaultHooks()
    {
        NetKitty.Logic.Vault.VaultHooks.QuickConnect = QuickConnect;
        NetKitty.Logic.Vault.VaultHooks.OpenSerial = serial => Terminal.OpenTerminal(serial.Id ?? "", serial.Label);
        NetKitty.Logic.Vault.VaultHooks.OpenSerialPort = settings =>
            Terminal.OpenTerminal(Pool.RegisterSerial(settings, settings.Path), settings.Path);
        NetKitty.Logic.Vault.VaultHooks.RunSnippet = (script, hosts) => Terminal.RunScript(script, hosts);
        NetKitty.Logic.Vault.VaultHooks.TerminalThemes = () =>
            TerminalTheme.Catalog.Select(t => (t.Id, t.Name)).ToList();
    }

    /// Connects to what the omnibox parsed, without saving a host. Returns why it can't.
    public string? QuickConnect(NetKitty.Logic.Vault.QuickConnectTarget target)
    {
        if (QuickConnectDetails(target, Pool.Vault.Hosts(), out var problem) is not { } open) return problem;
        var id = open.Telnet is { } telnet
            ? Pool.RegisterTelnet(telnet, target.Label, target.Command)
            : Pool.RegisterDirect(open.Ssh!, target.Label, target.Command);
        Terminal.OpenTerminal(id, target.Label);
        return null;
    }

    /// What a quick connect dials: SSH details or Telnet ones. Jump hosts must be saved hosts,
    /// as the core goes through saved hosts only; Mosh does not run on Windows.
    public static (DirectConnection? Ssh, TelnetConnection? Telnet)? QuickConnectDetails(
        NetKitty.Logic.Vault.QuickConnectTarget target, IReadOnlyList<HostRecord> saved, out string? problem)
    {
        problem = null;
        if (target.Kind == NetKitty.Logic.Vault.QuickConnectTarget.TargetKind.Mosh)
        {
            problem = MoshOnWindows.Unavailable;
            return null;
        }
        if (target.Kind == NetKitty.Logic.Vault.QuickConnectTarget.TargetKind.Telnet)
            return (null, new TelnetConnection(target.Host, target.Port));
        var jumps = new List<string>();
        foreach (var jump in target.Jumps)
        {
            var host = saved.FirstOrDefault(h => h.Id is not null
                && string.Equals(h.Address, jump.Host, StringComparison.OrdinalIgnoreCase) && h.Port == jump.Port);
            if (host is null)
            {
                problem = $"Save {jump.Label} as a host first: jump hosts go through saved hosts.";
                return null;
            }
            jumps.Add(host.Id!);
        }
        string? key = null;
        if (target.KeyPath is { Length: > 0 } path)
        {
            try { key = File.ReadAllText(System.Environment.ExpandEnvironmentVariables(path.Replace("~", System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile)))); }
            catch (Exception)
            {
                problem = $"Can’t read the key file {path}.";
                return null;
            }
        }
        if (string.IsNullOrEmpty(target.Username))
        {
            problem = "Say who to sign in as: user@host.";
            return null;
        }
        return (new DirectConnection(target.Host, target.Port, target.Username, null, key, null, null,
            JumpHostIds: jumps.ToArray(), AgentForwarding: target.AgentForwarding), null);
    }

    /// Asks the window for Settings at a page, as Ask AI's Open Settings does.
    public event Action<SettingsPage>? SettingsRequested;

    /// Opens a terminal tab on a saved host, connecting at once.
    public TerminalTabModel OpenTerminal(HostRecord host) => Terminal.OpenTerminal(host);

    /// Adds a terminal tab to the tab strip; the strip mirrors its title and status.
    void ShowTerminalTab(TerminalTabModel tab)
    {
        tab.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TerminalTabModel.Focused)
                && Tabs.Selected is { } selected && ReferenceEquals(selected.Content, tab))
                terminal?.Panel.ActivePaneChanged();
            if (e.PropertyName is nameof(TerminalTabModel.LayoutVersion) or nameof(TerminalTabModel.CustomTitle)) ScheduleRecordTabs();
        };
        Tabs.Add(new TabItem { Kind = TabKind.Terminal, Content = tab });
    }

    /// What is open goes to disk half a second after the last change, for the next launch.
    void ScheduleRecordTabs()
    {
        if (terminal is not { } hub || !hub.Workspaces.ReopenTabs) return;
        recordDelay?.Cancel();
        var delay = new CancellationTokenSource();
        recordDelay = delay;
        _ = Task.Delay(500, delay.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            Post(() => hub.RecordOpenTabs(Tabs.Items.Select(i => i.Content).OfType<TerminalTabModel>(),
                Tabs.Selected?.Content as TerminalTabModel));
        }, TaskScheduler.Default);
    }

    /// A terminal tab left the strip: its panes end, unless another tab took them.
    void TerminalTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ScheduleRecordTabs();
        if (e.Action is not (NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Replace) || e.OldItems is null) return;
        foreach (var item in e.OldItems.OfType<TabItem>())
        {
            if (item.Content is TerminalTabModel tab && !Tabs.Items.Any(i => ReferenceEquals(i.Content, tab)))
                Terminal.TabClosed(tab);
        }
    }

    // ---- Commands ----

    TerminalTabModel? ActiveTerminal => Tabs.Selected?.Content as TerminalTabModel;
    TerminalSessionModel? ActivePane => ActiveTerminal?.Focused;
    ITerminalPaneView? ActiveView => ActivePane?.View;

    /// The terminal's commands, for its keys (sent from the page through `Commands`), the
    /// palette and the menus.
    void RegisterTerminalCommands()
    {
        bool InTerminal() => ActiveTerminal is { Panes.Count: > 0 };
        void On(ShortcutAction action, Action run) => Commands.Register(action, run, InTerminal);

        On(ShortcutAction.Copy, () => ActiveView?.CopySelection());
        On(ShortcutAction.Paste, () => ActiveView?.Paste());
        On(ShortcutAction.SelectAll, () => ActiveView?.SelectAll());
        On(ShortcutAction.ClearScreen, () => ActiveView?.ClearScreen());
        On(ShortcutAction.Find, () => Terminal.Panel.OpenSearch());
        On(ShortcutAction.FindNext, () => { Terminal.Panel.Show(TerminalPanelPage.Search); Terminal.Panel.FindNext(); });
        On(ShortcutAction.FindPrevious, () => { Terminal.Panel.Show(TerminalPanelPage.Search); Terminal.Panel.FindPrevious(); });
        On(ShortcutAction.ScrollToTop, () => ActiveView?.ScrollToTop());
        On(ShortcutAction.ScrollToBottom, () => ActiveView?.ScrollToBottom());
        On(ShortcutAction.PageUp, () => ActiveView?.ScrollPages(-1));
        On(ShortcutAction.PageDown, () => ActiveView?.ScrollPages(1));
        On(ShortcutAction.BiggerText, () => Terminal.Settings.IncreaseFont());
        On(ShortcutAction.SmallerText, () => Terminal.Settings.DecreaseFont());
        On(ShortcutAction.ActualSize, () => Terminal.Settings.ResetFont());
        On(ShortcutAction.SidePanel, () => Terminal.Panel.Toggle());
        On(ShortcutAction.Reconnect, () =>
        {
            if (ActivePane is not { } pane) return;
            if (pane.ReconnectSecondsLeft is not null) pane.ReconnectNow(); else pane.Reconnect();
        });
        On(ShortcutAction.Disconnect, () => ActivePane?.Disconnect());

        On(ShortcutAction.SplitRight, () => ActiveTerminal?.SplitFocused(SplitAxis.Horizontal));
        On(ShortcutAction.SplitDown, () => ActiveTerminal?.SplitFocused(SplitAxis.Vertical));
        On(ShortcutAction.SplitWithHost, () =>
        {
            if (ActiveTerminal is not { } tab) return;
            ShowPalette(PaletteMode.Hosts, host => tab.Split(host.Id ?? "", host.Label, SplitAxis.Horizontal), "Split with…");
        });
        On(ShortcutAction.NextPane, () => ActiveTerminal?.FocusNext());
        On(ShortcutAction.PreviousPane, () => ActiveTerminal?.FocusPrevious());
        Commands.Register(ShortcutAction.FocusPane, index =>
        {
            PaneDirection[] directions = [PaneDirection.Left, PaneDirection.Right, PaneDirection.Up, PaneDirection.Down];
            if (index >= 0 && index < directions.Length) ActiveTerminal?.Focus(directions[index]);
        }, InTerminal);
        On(ShortcutAction.MaximizePane, () => ActiveTerminal?.ToggleZoom());
        Commands.Register(ShortcutAction.MovePaneToNewTab, MovePaneToNewTab, () => ActiveTerminal?.IsSplit == true);
        On(ShortcutAction.Broadcast, () => { if (ActiveTerminal is { } tab) tab.Broadcast = !tab.Broadcast; });
        On(ShortcutAction.SaveWorkspace, () => { if (ActiveTerminal is { } tab) Terminal.RequestSaveWorkspace(tab); });
        // In a split tab, Close closes the focused pane; the last pane closes the tab.
        Commands.Register(ShortcutAction.CloseTab, () => ActiveTerminal?.CloseFocused(), () => ActiveTerminal?.IsSplit == true);
        Commands.Register(ShortcutAction.ReopenClosedTab, ReopenClosedTerminalTab, () => closedTerminalTabs.Count > 0);
        On(ShortcutAction.DuplicateTab, DuplicateTerminalTab);
    }

    void MovePaneToNewTab()
    {
        if (ActiveTerminal is not { IsSplit: true } tab || tab.DetachPane(tab.Focused.Id) is not { } pane) return;
        ShowTerminalTab(new TerminalTabModel(Pool, pane));
    }

    /// Ctrl+Shift+T: the last terminal tab closed this run, with the same hosts and layout.
    public void ReopenClosedTerminalTab()
    {
        if (closedTerminalTabs.Count == 0) return;
        var saved = closedTerminalTabs[^1];
        closedTerminalTabs.RemoveAt(closedTerminalTabs.Count - 1);
        Terminal.OpenSaved(saved);
    }

    /// Ctrl+Shift+D: the same hosts in the same layout, in a new tab.
    public void DuplicateTerminalTab()
    {
        if (ActiveTerminal?.Snapshot() is { } saved) Terminal.OpenSaved(saved);
    }
}

/// SFTP on the terminal's shared connection when one to the host is up, so files open
/// without signing in again; otherwise the SFTP tab's own connection, with its own prompts.
public sealed class PoolSftpConnector(ConnectionPool pool, Func<ISftpConnector?> fallback) : ISftpConnector
{
    public async Task<IFileSource> OpenAsync(string hostId, CancellationToken cancel)
    {
        if (pool.Connections.TryGetValue(hostId, out var connection)
            && connection.IsConnected && connection.Ssh?.Connection is { } ssh)
        {
            var holder = Guid.NewGuid();
            var ui = SynchronizationContext.Current;
            void Release()
            {
                if (ui is null) pool.Release(hostId, holder);
                else ui.Post(_ => pool.Release(hostId, holder), null);
            }
            pool.Acquire(hostId, holder);
            try
            {
                connection.NoteOpening("SFTP");
                var sftp = await RemoteFileSource.WithCancel(cancel, handle => ssh.OpenSftp(handle));
                connection.NoteOpened("SFTP");
                return new RemoteFileSource(hostId, sftp, async () =>
                {
                    try { await sftp.Close(); } catch (Exception) { /* the connection went */ }
                    Release();
                });
            }
            catch
            {
                Release();
                throw;
            }
        }
        if (fallback() is not { } other) throw new CoreException.Locked();
        return await other.OpenAsync(hostId, cancel);
    }
}
