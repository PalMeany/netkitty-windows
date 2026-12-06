using System.Text;
using NetKitty.Core.Ffi;
using NetKitty.Logic.App;
using NetKitty.Logic.Shell;
using NetKitty.Logic.Terminal;
using NetKitty.Logic.Workspace;
using Xunit;

namespace NetKitty.Tests.Terminal;

public class TerminalHubTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("nk-hub-").FullName;
    public void Dispose() => Directory.Delete(dir, true);

    (TerminalHub Hub, FakeConnector Connector, FakeVault Vault, List<TerminalTabModel> Shown) MakeHub()
    {
        var connector = new FakeConnector();
        var vault = new FakeVault();
        vault.HostList.Add(TestData.Host("web-1", "192.0.2.10") with { Id = "h1" });
        vault.HostList.Add(TestData.Host("db", "192.0.2.11") with { Id = "h2" });
        var pool = new ConnectionPool { Connector = connector, Vault = vault };
        var environment = new TerminalEnvironment(dir, new MemoryPreferenceStore());
        var hub = new TerminalHub(pool, environment, new MemorySecretStore(), () => null);
        var shown = new List<TerminalTabModel>();
        hub.ShowTab = shown.Add;
        hub.ActiveTabProvider = () => shown.LastOrDefault();
        return (hub, connector, vault, shown);
    }

    [Fact]
    public void SendingFromThePanelGoesToTheFocusedPaneAndIsRemembered() => UiLoop.Run(async () =>
    {
        var (hub, connector, _, shown) = MakeHub();
        var tab = hub.OpenTerminal("h1", "web-1");
        Assert.Same(tab, Assert.Single(shown));
        await UiLoop.Until(() => tab.CanSend);
        hub.Send("uptime\n", run: true);
        var channel = connector.Links[0].Channels[0];
        await UiLoop.Until(() => channel.WrittenText == "uptime\r");
        Assert.Equal("uptime", hub.Sent.Entries[0].Command);
        Assert.Equal("web-1", hub.Sent.Entries[0].HostLabel);
        Assert.Single(hub.History.Records);
    });

    [Fact]
    public void ASnippetRunsOnEachOfItsHostsInATabOfItsOwn() => UiLoop.Run(async () =>
    {
        var (hub, connector, _, shown) = MakeHub();
        var snippet = new SnippetRecord("s1", "df", "df -h", [], false, "", ["h1", "gone", "h2", "h1"]);
        hub.RunSnippet(snippet);
        Assert.Equal(["web-1", "db"], shown.Select(t => t.Title));
        await UiLoop.Until(() => connector.Links.Count == 2 && connector.Links.All(l => l.Channels.Count == 1));
        await UiLoop.Until(() => connector.Links.All(l => l.Channels[0].WrittenText == "df -h\r"));
        Assert.Equal("web-1 +1", hub.Sent.Entries[0].HostLabel);
    });

    [Fact]
    public void AWorkspaceSavesHostsAndOpensAsOneTab() => UiLoop.Run(async () =>
    {
        var (hub, connector, vault, shown) = MakeHub();
        var tab = hub.OpenTerminal("h1", "web-1");
        tab.Split("h2", "db", SplitAxis.Vertical);
        Assert.Null(hub.SaveWorkspace(tab, "prod"));
        Assert.Equal("prod", tab.Title);
        var saved = Assert.Single(hub.Workspaces.Workspaces);
        Assert.Equal(["h1", "h2"], saved.Root.Leaves.Select(p => p.HostId));

        vault.HostList.RemoveAll(h => h.Id == "h2");
        var opened = hub.OpenWorkspace(saved)!;
        Assert.Same(opened, shown[^1]);
        Assert.Single(opened.Panes);
        Assert.NotNull(opened.Note);
        Assert.Equal("prod", opened.Title);
        await UiLoop.Until(() => opened.IsLive);
    });

    [Fact]
    public void OpenTabsReopenAtTheNextLaunch() => UiLoop.Run(async () =>
    {
        var (hub, _, _, _) = MakeHub();
        hub.Workspaces.ReopenTabs = true;
        var tab = hub.OpenTerminal("h1", "web-1");
        tab.Split("h2", "db", SplitAxis.Horizontal);
        hub.OpenTerminal("h2", "db");
        hub.RecordOpenTabs([tab], tab);

        var (again, _, _, shown) = MakeHub();
        again.ReopenTabs();
        var reopened = Assert.Single(shown);
        Assert.Equal(["web-1", "db"], reopened.Panes.Select(p => p.HostLabel));
        await UiLoop.Until(() => reopened.Panes.All(p => p.IsLive));
    });

    [Fact]
    public void TheHostsLogSettingStartsARecording() => UiLoop.Run(async () =>
    {
        var (hub, _, vault, _) = MakeHub();
        vault.HostList[0] = vault.HostList[0].WithSessionLogging(true);
        hub.SessionLogs.FolderPath = Path.Combine(dir, "logs");
        var tab = hub.OpenTerminal("h1", "web-1");
        await UiLoop.Until(() => tab.IsLive);
        Assert.True(tab.Focused.IsRecording);
        hub.ToggleRecording(tab.Focused);
        Assert.False(tab.Focused.IsRecording);
    });

    [Fact]
    public void ThePanelSearchesTheFocusedPanesView() => UiLoop.Run(async () =>
    {
        var (hub, _, _, _) = MakeHub();
        var tab = hub.OpenTerminal("h1", "web-1");
        var view = new FakePaneView();
        tab.Focused.View = view;
        hub.Panel.OpenSearch();
        Assert.Equal(TerminalPanelPage.Search, hub.Panel.Page);
        Assert.Equal(1, hub.Panel.SearchFocusRequest);
        hub.Panel.SearchQuery = "error";
        Assert.Equal(("error", false, true), view.Searches[^1]);
        hub.Panel.SearchRegex = true;
        hub.Panel.FindPrevious();
        Assert.Equal(("error", true, false), view.Searches[^1]);
        hub.Panel.SearchResultsChanged(1, 4);
        Assert.Equal("2 of 4", hub.Panel.SearchSummary);
        hub.Panel.ClearSearch();
        Assert.True(view.Cleared);
        Assert.Equal("", hub.Panel.SearchSummary);
        hub.Panel.Toggle();
        Assert.False(hub.Panel.IsOpen);
        await Task.CompletedTask;
    });

    [Fact]
    public void AThemeGoesToTheHostThatHasItsOwn()
    {
        var (hub, _, vault, _) = MakeHub();
        UiLoop.Run(() =>
        {
            var tab = hub.OpenTerminal("h1", "web-1");
            Assert.Null(hub.Panel.ThemedHost);
            hub.Panel.PickTheme("nord");
            Assert.Equal("nord", hub.Settings.ThemeId);
            Assert.Equal("nord", hub.Theme(tab.Focused, darkAppearance: true).Id);

            vault.HostList[0] = vault.HostList[0].WithTerminalThemeId("dracula");
            Assert.Equal("dracula", hub.Panel.SelectedThemeId);
            Assert.Equal("dracula", hub.Theme(tab.Focused, darkAppearance: true).Id);
            tab.CloseAll();
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void TheTailKeepsPlainLines()
    {
        var tail = new TerminalTextTail(limit: 3);
        tail.Append(Encoding.UTF8.GetBytes("one\r\n\u001b[31mtwo\u001b[0m\r\nthree\r\nfour\r\n$ ls"));
        Assert.Equal(["three", "four", "$ ls"], tail.LastLines(3));
        Assert.Equal(["$ ls"], tail.LastLines(1));
    }

    [Fact]
    public void ClosingATabInTheStripEndsItsPanes()
    {
        var environment = new AppEnvironment { DataDirectory = dir, SecretStore = new MemorySecretStore() };
        var app = new AppModel(environment);
        var vault = new FakeVault();
        vault.HostList.Add(TestData.Host("web-1", "192.0.2.10") with { Id = "h1" });
        app.Pool.Vault = vault;
        app.Pool.Connector = new FakeConnector();
        UiLoop.Run(async () =>
        {
            var tab = app.Terminal.OpenTerminal("h1", "web-1");
            var item = Assert.Single(app.Tabs.Items, i => i.Kind == TabKind.Terminal);
            Assert.Same(app.Tabs.Selected, item);
            Assert.Same(tab, app.Terminal.ActiveTab);
            await UiLoop.Until(() => tab.IsLive);
            tab.Focused.TitleChanged("vim");
            Assert.Equal("web-1 — vim", item.Title);
            app.Tabs.Items.Remove(item);
            Assert.IsType<SessionPhase.Ended>(tab.Focused.Phase);
            Assert.Empty(app.Pool.Connections);
        });
    }

    sealed class FakePaneView : ITerminalPaneView
    {
        public readonly List<(string, bool, bool)> Searches = [];
        public bool Cleared;
        public event Action<int, int>? SearchResults { add { } remove { } }
        public void FocusTerminal() { }
        public void Search(string query, bool caseSensitive, bool regex, bool backwards, bool incremental) =>
            Searches.Add((query, backwards, incremental));
        public void ClearSearch() => Cleared = true;
        public void CopySelection() { }
        public void Paste() { }
        public void SelectAll() { }
        public void ClearScreen() { }
        public int Scrolled;
        public void ScrollToTop() => Scrolled = -1000;
        public void ScrollToBottom() => Scrolled = 1000;
        public void ScrollPages(int pages) => Scrolled += pages;
    }
}
