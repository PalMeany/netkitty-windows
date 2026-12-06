using System.Collections.Specialized;
using System.ComponentModel;
using NetKitty.Logic.Shell;
using NetKitty.Logic.Terminal;

namespace NetKitty.Logic.App;

/// The terminal area's part of the app model. Owner: terminal.
public sealed partial class AppModel
{
    TerminalHub? terminal;
    bool reopened;
    CancellationTokenSource? recordDelay;

    /// Terminal tabs' shared state. Made on first use, on the UI thread.
    public TerminalHub Terminal => terminal ??= MakeTerminal();

    TerminalHub MakeTerminal()
    {
        var environment = new TerminalEnvironment(Environment.DataDirectory,
            JsonPreferenceStore.InDataDirectory(Environment.DataDirectory));
        TerminalEnvironment.Shared = environment;
        var hub = new TerminalHub(Pool, environment, Environment.SecretStore, () => Core)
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
        hub.Multiplayer.Backend = Core is { } core ? new CoreMultiplayerBackend(core) : null;
        Tabs.Items.CollectionChanged += TerminalTabsChanged;
        Tabs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(SessionTabs.Selected)) return;
            hub.Panel.ActivePaneChanged();
            ScheduleRecordTabs();
        };
        // Reopens last run's tabs once, at the first unlock, when Settings asks for it.
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(Phase) || Phase != AppPhase.Unlocked || reopened) return;
            reopened = true;
            if (hub.Workspaces.ReopenTabs) hub.ReopenTabs();
        };
        if (Phase == AppPhase.Unlocked && !reopened)
        {
            reopened = true;
            if (hub.Workspaces.ReopenTabs) hub.ReopenTabs();
        }
        return hub;
    }

    /// Opens a terminal tab on a saved host, connecting at once.
    public TerminalTabModel OpenTerminal(NetKitty.Core.Ffi.HostRecord host) => Terminal.OpenTerminal(host);

    /// Adds a terminal tab to the tab strip and keeps its title in step.
    void ShowTerminalTab(TerminalTabModel tab)
    {
        var item = new TabItem { Kind = TabKind.Terminal, Content = tab, Title = tab.Title };
        tab.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TerminalTabModel.Title) or null) item.Title = tab.Title;
            if (e.PropertyName is nameof(TerminalTabModel.Focused) && ReferenceEquals(Tabs.Selected, item))
                terminal?.Panel.ActivePaneChanged();
            if (e.PropertyName is nameof(TerminalTabModel.LayoutVersion) or nameof(TerminalTabModel.CustomTitle)) ScheduleRecordTabs();
        };
        Tabs.Add(item);
    }

    /// What is open goes to disk half a second after the last change, for the next launch.
    void ScheduleRecordTabs()
    {
        if (terminal is not { } hub || !hub.Workspaces.ReopenTabs) return;
        recordDelay?.Cancel();
        var delay = new CancellationTokenSource();
        recordDelay = delay;
        var context = SynchronizationContext.Current;
        _ = Task.Delay(500, delay.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            void Record() => hub.RecordOpenTabs(Tabs.Items.Select(i => i.Content).OfType<TerminalTabModel>(),
                Tabs.Selected?.Content as TerminalTabModel);
            if (context is null) Record(); else context.Post(_ => Record(), null);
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
}
