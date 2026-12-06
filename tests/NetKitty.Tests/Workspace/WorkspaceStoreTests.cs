using System.Text.Json;
using NetKitty.Logic.Terminal;
using NetKitty.Logic.Workspace;
using Xunit;
using static NetKitty.Logic.Workspace.SplitNode;

namespace NetKitty.Tests.Workspace;

public class WorkspaceStoreTests : IDisposable
{
    readonly string folder = Path.Combine(Path.GetTempPath(), "nk-workspaces-" + Guid.NewGuid().ToString("N"));
    readonly MemoryPreferenceStore preferences = new();

    public void Dispose()
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
    }

    WorkspaceStore Store() => new(folder, preferences);

    static SplitNode<WorkspacePane> Pane(string host) => Leaf(new WorkspacePane(host));

    static SplitNode<WorkspacePane> WebAndDb =>
        Split(SplitAxis.Horizontal, 0.6, Pane("web"), Split(SplitAxis.Vertical, 0.5, Pane("db"), Pane("local")));

    string FilePath(string name) => Path.Combine(folder, name);

    [Fact]
    public void SavedWorkspacesComeBackInANewStore()
    {
        var first = Store();
        var saved = first.Save("  Prod\nboxes ", WebAndDb);
        Assert.NotNull(saved);
        Assert.Equal("Prod boxes", saved.Name); // one line, trimmed
        Assert.Equal(3, saved.PaneCount);
        var again = Store();
        Assert.Equal(["Prod boxes"], again.Workspaces.Select(w => w.Name));
        Assert.Equal(WebAndDb, again.Workspaces[0].Root); // the layout and its ratios
        Assert.Equal(saved, again.Find(saved.Id));
        Assert.Null(again.Find(Guid.NewGuid()));
    }

    [Fact]
    public void ListedByName()
    {
        var store = Store();
        store.Save("staging", Pane("a"));
        store.Save("Edge 10", Pane("b"));
        store.Save("Edge 9", Pane("c"));
        Assert.Equal(["Edge 9", "Edge 10", "staging"], store.Workspaces.Select(w => w.Name));
    }

    [Fact]
    public void TheSameNameListsOldestFirst()
    {
        var store = Store();
        var later = store.Save("Prod", Pane("b"), DateTimeOffset.UnixEpoch.AddDays(2))!;
        var earlier = store.Save("Prod", Pane("a"), DateTimeOffset.UnixEpoch.AddDays(1))!;
        Assert.Equal([earlier.Id, later.Id], store.Workspaces.Select(w => w.Id));
    }

    [Fact]
    public void ChangesAreAnnounced()
    {
        var store = Store();
        var changed = new List<string?>();
        store.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        store.Save("One", Pane("a"));
        store.ReopenTabs = false;
        Assert.Contains(nameof(WorkspaceStore.Workspaces), changed);
        Assert.Contains(nameof(WorkspaceStore.ReopenTabs), changed);
    }

    [Fact]
    public void RenameAndDelete()
    {
        var store = Store();
        var saved = store.Save("One", Pane("a"))!;
        store.Rename(saved.Id, "   ");
        Assert.Equal("One", store.Workspaces[0].Name); // an empty name changes nothing
        store.Rename(saved.Id, " Two ");
        Assert.Equal("Two", Store().Workspaces[0].Name);
        Assert.Equal(saved.Id, Store().Workspaces[0].Id);
        store.Delete(saved.Id);
        Assert.Empty(store.Workspaces);
        Assert.Empty(Store().Workspaces);
        Assert.False(File.Exists(FilePath(WorkspaceStore.WorkspacesFile)));
    }

    [Fact]
    public void NamesHaveADefaultAndALimit()
    {
        var store = Store();
        Assert.Equal("Workspace", store.Save("", Pane("a"))?.Name);
        Assert.Equal(WorkspaceStore.MaxNameLength, store.Save(new string('x', 200), Pane("a"))?.Name.Length);
        Assert.Equal("Workspace 2", store.SuggestedName("Workspace"));
        store.Save("workspace 2", Pane("a"));
        Assert.Equal("Workspace 3", store.SuggestedName("Workspace"));
        Assert.Equal("web-1", store.SuggestedName("web-1"));
    }

    [Fact]
    public void QuickConnectsAreNotSaved()
    {
        var store = Store();
        var quick = WorkspacePane.QuickConnectPrefix + Guid.NewGuid();
        var saved = store.Save("Mixed", Split(SplitAxis.Horizontal, 0.5, Pane("web"), Pane(quick)));
        Assert.Equal(Pane("web"), saved?.Root);
        Assert.Null(store.Save("Only quick", Pane(quick)));
        Assert.Null(store.Save("Nothing", Pane("")));
        Assert.Single(store.Workspaces);
    }

    [Fact]
    public void DeletedHostsAreLeftOutWhenOpening()
    {
        var alive = new HashSet<string> { "web" };
        var (root, dropped) = SavedWorkspace.Resolve(WebAndDb, alive.Contains);
        Assert.Equal(Split(SplitAxis.Horizontal, 0.6, Pane("web"), Pane("local")), root); // local needs no host
        Assert.Equal(1, dropped);
        var none = SavedWorkspace.Resolve(Pane("gone"), _ => false);
        Assert.Null(none.Root);
        Assert.Equal(1, none.Dropped);
        Assert.Equal(0, SavedWorkspace.Resolve(WebAndDb, _ => true).Dropped);
    }

    [Fact]
    public void DroppedNotes()
    {
        Assert.Null(SavedWorkspace.DroppedNote(0));
        Assert.Equal("1 pane was left out: its host is no longer in the vault.", SavedWorkspace.DroppedNote(1));
        Assert.Equal("3 panes were left out: their hosts are no longer in the vault.", SavedWorkspace.DroppedNote(3));
    }

    [Fact]
    public void AnUnreadableFileCountsAsNone()
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(FilePath(WorkspaceStore.WorkspacesFile), "{ not json");
        var store = Store();
        Assert.Empty(store.Workspaces);
        store.Save("Fresh", Pane("a"));
        Assert.Equal(["Fresh"], Store().Workspaces.Select(w => w.Name));
    }

    [Fact]
    public void AWorkspaceWithMissingPartsSpoilsTheFile()
    {
        Directory.CreateDirectory(folder);
        foreach (var json in new[]
        {
            """{"version":1,"workspaces":[{"id":"6f1c1b8e-8c1a-4a57-9b7e-0c1d2e3f4a5b","name":"x","created":"2026-01-01T00:00:00Z"}]}""",
            """{"version":1,"workspaces":[{"id":"6f1c1b8e-8c1a-4a57-9b7e-0c1d2e3f4a5b","name":null,"root":{"pane":{"hostId":"a"}},"created":"2026-01-01T00:00:00Z"}]}""",
            """{"version":1,"workspaces":[{"id":"6f1c1b8e-8c1a-4a57-9b7e-0c1d2e3f4a5b","name":"x","root":{"pane":{}},"created":"2026-01-01T00:00:00Z"}]}""",
            """{"version":1}""",
        })
        {
            File.WriteAllText(FilePath(WorkspaceStore.WorkspacesFile), json);
            Assert.Empty(Store().Workspaces);
        }
        File.WriteAllText(FilePath(WorkspaceStore.WorkspacesFile),
            """{"version":1,"workspaces":[{"id":"6f1c1b8e-8c1a-4a57-9b7e-0c1d2e3f4a5b","name":"x","root":{"pane":{"hostId":"a"}},"created":"2026-01-01T00:00:00Z"}]}""");
        Assert.Equal(Pane("a"), Assert.Single(Store().Workspaces).Root);
    }

    [Fact]
    public void FilesAreOnlyForTheUser()
    {
        if (OperatingSystem.IsWindows()) return; // %LOCALAPPDATA% is the user's own
        Store().Save("Mine", Pane("a"));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(FilePath(WorkspaceStore.WorkspacesFile)));
        Assert.False(File.Exists(FilePath(WorkspaceStore.WorkspacesFile) + ".tmp"));
    }

    [Fact]
    public void AWriteThatFailsSaysWhy()
    {
        Directory.CreateDirectory(folder);
        // A folder where the file should go: the move fails.
        Directory.CreateDirectory(FilePath(WorkspaceStore.WorkspacesFile));
        var store = Store();
        Assert.NotNull(store.Save("Mine", Pane("a")));
        Assert.StartsWith("NetKitty can’t save workspaces.json", store.LastError);
        Directory.Delete(FilePath(WorkspaceStore.WorkspacesFile));
        store.Save("Again", Pane("a"));
        Assert.Null(store.LastError);
    }

    [Fact]
    public void TheFileHoldsHostIDsAndLayoutOnly()
    {
        Store().Save("Mine", WebAndDb);
        var text = File.ReadAllText(FilePath(WorkspaceStore.WorkspacesFile));
        using var json = JsonDocument.Parse(text);
        Assert.Equal(1, json.RootElement.GetProperty("version").GetInt32());
        var workspace = json.RootElement.GetProperty("workspaces")[0];
        Assert.Equal(["created", "id", "name", "root"], workspace.EnumerateObject().Select(p => p.Name).Order());
        Assert.Contains("\"hostId\": \"web\"", text);
    }

    // Reopen

    [Fact]
    public void ReopenIsOnByDefaultAndRoundTrips()
    {
        var store = Store();
        Assert.True(store.ReopenTabs);
        Assert.Null(store.OpenTabsToRestore());
        var open = new OpenTabs([new SavedTab(WebAndDb, Focused: 2), new SavedTab(Pane("db"), "Logs")], 1);
        store.RecordOpenTabs(open);
        Assert.Equal(open, Store().OpenTabsToRestore());
        var text = File.ReadAllText(FilePath(WorkspaceStore.OpenTabsFile));
        Assert.DoesNotContain("\"title\": null", text); // no title, no key
    }

    [Fact]
    public void NoSelectionRoundTrips()
    {
        var open = new OpenTabs([new SavedTab(Pane("a"))]);
        Store().RecordOpenTabs(open);
        Assert.Equal(open, Store().OpenTabsToRestore());
        Assert.Null(Store().OpenTabsToRestore()!.Selected);
    }

    [Fact]
    public void NoTabsLeavesNothingToReopen()
    {
        var store = Store();
        store.RecordOpenTabs(new OpenTabs([new SavedTab(Pane("a"))]));
        store.RecordOpenTabs(new OpenTabs([]));
        Assert.Null(Store().OpenTabsToRestore());
        Assert.False(File.Exists(FilePath(WorkspaceStore.OpenTabsFile)));
    }

    [Fact]
    public void TurningReopenOffForgetsTheTabs()
    {
        var store = Store();
        store.RecordOpenTabs(new OpenTabs([new SavedTab(Pane("a"))], 0));
        store.ReopenTabs = false;
        Assert.False(File.Exists(FilePath(WorkspaceStore.OpenTabsFile)));
        store.RecordOpenTabs(new OpenTabs([new SavedTab(Pane("a"))], 0));
        Assert.Null(store.OpenTabsToRestore());
        var later = Store();
        Assert.False(later.ReopenTabs); // the choice is kept
        Assert.False(preferences.GetBool(WorkspaceStore.ReopenTabsKey));
        later.ReopenTabs = true;
        Assert.Null(later.OpenTabsToRestore()); // nothing was recorded while off
    }

    [Fact]
    public void ForgetAllRemovesBothFiles()
    {
        var store = Store();
        store.Save("Mine", Pane("a"));
        store.RecordOpenTabs(new OpenTabs([new SavedTab(Pane("a"))], 0));
        store.ForgetAll();
        Assert.Empty(store.Workspaces);
        var later = Store();
        Assert.Empty(later.Workspaces);
        Assert.Null(later.OpenTabsToRestore());
    }

    [Fact]
    public void TheDataFolderIsMadeOnFirstSave()
    {
        var nested = Path.Combine(folder, "deeper");
        var store = new WorkspaceStore(nested, preferences);
        store.Save("Mine", Pane("a"));
        Assert.True(File.Exists(Path.Combine(nested, WorkspaceStore.WorkspacesFile)));
    }

    // From a live tab

    [Fact]
    public void ASavedTabKeepsHostsLayoutAndFocus()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        var layout = new PaneLayout(a);
        layout.Split(b, SplitAxis.Horizontal);
        layout.Split(c, SplitAxis.Vertical);
        layout.SetRatio(0.7, []);
        var hosts = new Dictionary<Guid, string> { [a] = "web", [b] = "local", [c] = "db" };
        var tab = SavedTab.FromLayout("Prod", layout, id => hosts.GetValueOrDefault(id));
        Assert.NotNull(tab);
        Assert.Equal(Split(SplitAxis.Horizontal, 0.7, Pane("web"), Split(SplitAxis.Vertical, 0.5, Pane("local"), Pane("db"))), tab.Root);
        Assert.Equal(2, tab.Focused);
        Assert.Equal("Prod", tab.Title);
    }

    [Fact]
    public void ASavedTabLeavesOutQuickConnects()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        var layout = new PaneLayout(a);
        layout.Split(b, SplitAxis.Horizontal);
        var hosts = new Dictionary<Guid, string> { [a] = WorkspacePane.QuickConnectPrefix + "x", [b] = "db" };
        var tab = SavedTab.FromLayout(null, layout, id => hosts.GetValueOrDefault(id));
        Assert.NotNull(tab);
        Assert.Equal(Pane("db"), tab.Root);
        Assert.Equal(0, tab.Focused); // b, focused, is now the only pane
        layout.Focus(a);
        Assert.Equal(0, SavedTab.FromLayout(null, layout, id => hosts.GetValueOrDefault(id))!.Focused); // the focused pane went; the first one stands in
        Assert.Null(SavedTab.FromLayout(null, new PaneLayout(a), id => hosts.GetValueOrDefault(id)));
    }

    // Opening a saved tab

    [Fact]
    public void RestoreMakesEachPaneAndKeepsTheFocus()
    {
        var saved = new SavedTab(WebAndDb, "Prod", Focused: 1);
        var made = new List<(string Host, Guid Id)>();
        var (layout, dropped) = saved.Restore(_ => true, pane =>
        {
            var id = Guid.NewGuid();
            made.Add((pane.HostId, id));
            return id;
        });
        Assert.NotNull(layout);
        Assert.Equal(0, dropped);
        Assert.Equal(["web", "db", "local"], made.Select(m => m.Host));
        Assert.Equal(made.Select(m => m.Id), layout.Panes);
        Assert.Equal(made[1].Id, layout.Focused);
        Assert.Equal(WebAndDb.Map(_ => 0), layout.Root.Map(_ => 0)); // the same splits and ratios
    }

    [Fact]
    public void RestoreLeavesOutWhatIsGoneAndFocusesTheFirstPane()
    {
        var saved = new SavedTab(WebAndDb, Focused: 2);
        var (layout, dropped) = saved.Restore(host => host != "db", _ => Guid.NewGuid());
        Assert.Equal(1, dropped);
        Assert.Equal(2, layout!.Panes.Count);
        Assert.Equal(layout.Panes[0], layout.Focused); // the saved focus no longer points at the same pane
    }

    [Fact]
    public void RestoreSkipsPanesThatCannotBeMadeAndTheSameHostTwice()
    {
        var saved = new SavedTab(Split(SplitAxis.Horizontal, 0.5, Pane("local"), Split(SplitAxis.Vertical, 0.5, Pane("local"), Pane("web"))));
        var (layout, dropped) = saved.Restore(_ => true, pane => pane.HostId == "web" ? null : Guid.NewGuid());
        Assert.Equal(0, dropped);
        Assert.Equal(2, layout!.Panes.Count);
        Assert.Equal(SplitAxis.Horizontal, ((SplitNode<Guid>.Split)layout.Root).Axis);
        Assert.Null(saved.Restore(_ => true, _ => null).Layout);
        Assert.Equal((null, 1), new SavedTab(Pane("gone")).Restore(_ => false, _ => Guid.NewGuid()));
    }

    [Fact]
    public void ASnapshotKeepsTheTabsWithSomethingToSave()
    {
        var tabs = new[] { "quick", "web", "selected-db" };
        var open = OpenTabs.Snapshot(tabs, t => t == "quick" ? null : new SavedTab(Pane(t)), t => t.StartsWith("selected"));
        Assert.Equal(new OpenTabs([new SavedTab(Pane("web")), new SavedTab(Pane("selected-db"))], 1), open);
        Assert.Null(OpenTabs.Snapshot(tabs, t => new SavedTab(Pane(t)), _ => false).Selected);
    }
}
