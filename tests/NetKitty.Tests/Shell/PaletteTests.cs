using NetKitty.Core.Ffi;
using NetKitty.Logic.App;
using NetKitty.Logic.Shell;
using Xunit;

namespace NetKitty.Tests.Shell;

public class PaletteSearchTests
{
    [Fact]
    public void RanksPrefixThenWordThenSubstringThenLetters()
    {
        var prefix = PaletteSearch.Score("pro", "production")!.Value;
        var word = PaletteSearch.Score("pro", "eu-production")!.Value;
        var inside = PaletteSearch.Score("duc", "production")!.Value;
        var letters = PaletteSearch.Score("pdn", "production")!.Value;
        Assert.True(prefix > word && word > inside && inside > letters);
        Assert.Null(PaletteSearch.Score("xyz", "production"));
        Assert.Equal(0, PaletteSearch.Score("  ", "anything"));
    }

    [Fact]
    public void IgnoresCaseAndDiacritics()
    {
        Assert.NotNull(PaletteSearch.Score("CAFE", "café-server"));
        Assert.NotNull(PaletteSearch.Score("Ünï", "uniq"));
        Assert.Equal(PaletteSearch.Score("web", new[] { "x", "web-1" }), PaletteSearch.Score("web", "web-1"));
    }
}

public class PaletteModelTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("nk-palette-").FullName;
    readonly List<AppModel> apps = new();

    public void Dispose()
    {
        apps.ForEach(a => a.Dispose());
        Directory.Delete(dir, true);
    }

    async Task<AppModel> AppWithHosts(params string[] labels)
    {
        var app = new AppModel(new AppEnvironment { DataDirectory = dir, SecretStore = new MemorySecretStore() });
        apps.Add(app);
        app.Start();
        await app.CreateLocalVault();
        var i = 1;
        foreach (var label in labels) app.Core!.SaveHost(TestData.Host(label, $"192.0.2.{i++}"));
        app.Vault.Reload();
        return app;
    }

    [Fact]
    public async Task ListsRecentThenHostsThenTabs()
    {
        var app = await AppWithHosts("web", "db", "mail");
        var db = app.Vault.Hosts.First(h => h.Label == "db");
        app.Recent.Record(db.Id!);
        app.Tabs.Add(new TabItem { Kind = TabKind.Terminal, Title = "web" });
        var palette = new PaletteModel(app, PaletteMode.Hosts);
        Assert.Equal(["Recent connections", "Hosts", "Tabs"], palette.Sections.Select(s => s.Title));
        Assert.Equal("db", palette.Sections[0].Entries.Single().Title);
        Assert.Equal(["db", "mail", "web"], palette.Sections[1].Entries.Select(e => e.Title));
    }

    [Fact]
    public async Task TypingFiltersAndRanks()
    {
        var app = await AppWithHosts("web-1", "db", "staging-web");
        var palette = new PaletteModel(app, PaletteMode.Hosts) { Query = "web" };
        var hosts = palette.Sections.Single(s => s.Title == "Hosts").Entries.Select(e => e.Title);
        Assert.Equal(["web-1", "staging-web"], hosts);
        Assert.DoesNotContain(palette.Sections, s => s.Title == "Recent connections");
        palette.Query = "192.0.2.2";
        Assert.Equal("db", palette.Flat.Single().Title);
    }

    [Fact]
    public async Task OpeningAHostGoesThroughTheOpenerAndIntoRecents()
    {
        var app = await AppWithHosts("web");
        var opened = new List<string>();
        app.Palette.OpenHost = h => opened.Add(h.Label);
        var palette = new PaletteModel(app, PaletteMode.Hosts);
        var dismissed = 0;
        palette.Dismissed += () => dismissed++;
        Assert.True(palette.Activate());
        Assert.Equal(["web"], opened);
        Assert.Equal(1, dismissed);
        Assert.Equal(app.Vault.Hosts[0].Id, app.Recent.Ids.Single());
    }

    [Fact]
    public async Task WithoutAnOpenerAHostOpensATab()
    {
        var app = await AppWithHosts("web");
        new PaletteModel(app, PaletteMode.Hosts).Activate();
        var tab = Assert.Single(app.Tabs.Sessions);
        Assert.Equal("web", tab.Title);
        Assert.Same(tab, app.Tabs.Selected);
    }

    [Fact]
    public async Task PickingAHostHandsItBack()
    {
        var app = await AppWithHosts("web", "db");
        app.Tabs.Add(new TabItem { Kind = TabKind.Terminal, Title = "web" });
        HostRecord? picked = null;
        var palette = new PaletteModel(app, PaletteMode.JumpTo, h => picked = h, "Pick a host to split with");
        Assert.Equal(PaletteMode.Hosts, palette.Mode);
        Assert.Equal(["Hosts"], palette.Sections.Select(s => s.Title));
        Assert.Equal("Pick a host to split with", palette.Placeholder);
        palette.SwitchMode(PaletteMode.JumpTo);
        Assert.Equal(PaletteMode.Hosts, palette.Mode);
        palette.Move(1);
        palette.Activate();
        Assert.Equal("web", picked?.Label);
        Assert.Single(app.Tabs.Sessions);
    }

    [Fact]
    public async Task JumpToListsTabsSectionsAndWhatCanRun()
    {
        var app = await AppWithHosts();
        for (var i = 0; i < 8; i++) app.Tabs.Add(new TabItem { Kind = TabKind.Terminal, Title = $"t{i}" });
        app.Commands.Register(ShortcutAction.Lock, app.Lock);
        var sections = new List<string>();
        app.Palette.ShowVaultSection = sections.Add;
        var palette = new PaletteModel(app, PaletteMode.JumpTo);
        Assert.Equal(["Tabs", "Go to", "Actions"], palette.Sections.Select(s => s.Title));
        var tabs = palette.Sections[0].Entries;
        Assert.Equal("Ctrl+1", tabs[0].Shortcut);
        Assert.Equal("Ctrl+8", tabs[7].Shortcut); // t5
        Assert.Null(tabs[8].Shortcut); // t6
        Assert.Equal("Ctrl+9", tabs[9].Shortcut); // the last
        Assert.Equal(["Lock NetKitty"], palette.Sections[2].Entries.Select(e => e.Title));
        palette.Query = "snip";
        palette.Activate();
        Assert.Equal(["snippets"], sections);
        Assert.Same(app.Tabs.VaultsTab, app.Tabs.Selected);
    }

    [Fact]
    public async Task BackspaceOnAnEmptyJumpToGoesBack()
    {
        var app = await AppWithHosts();
        var palette = new PaletteModel(app, PaletteMode.JumpTo);
        Assert.True(palette.BackspaceInEmptyField());
        Assert.Equal(PaletteMode.Hosts, palette.Mode);
        Assert.False(palette.BackspaceInEmptyField());
    }

    [Fact]
    public async Task QuickConnectAndExtraSectionsComeFromOtherAreas()
    {
        var app = await AppWithHosts();
        app.Palette.QuickConnect = q => q.Contains('@') ? new PaletteEntry("quick", "ssh " + q, () => { }) : null;
        app.Palette.Extra.Add((mode, q) => mode == PaletteMode.Hosts ? [new PaletteSection("Workspaces", [new("ws", "prod", () => { })])] : []);
        var palette = new PaletteModel(app, PaletteMode.Hosts) { Query = "root@192.0.2.9" };
        Assert.Equal("Quick connect", palette.Sections[0].Title);
        palette.Query = "";
        Assert.Contains(palette.Sections, s => s.Title == "Workspaces");
    }

    [Fact]
    public async Task MovingStaysInRange()
    {
        var app = await AppWithHosts("a", "b");
        var palette = new PaletteModel(app, PaletteMode.Hosts);
        palette.Move(-1);
        Assert.Equal(0, palette.Highlighted);
        palette.Move(5);
        Assert.Equal(1, palette.Highlighted);
        palette.Query = "zzz";
        Assert.False(palette.Activate());
    }
}
