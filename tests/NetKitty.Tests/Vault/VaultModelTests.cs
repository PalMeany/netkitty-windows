using NetKitty.Core.Ffi;
using NetKitty.Logic.App;
using NetKitty.Logic.Shell;
using NetKitty.Logic.Terminal;
using NetKitty.Logic.Vault;
using Xunit;

namespace NetKitty.Tests.Vault;

public class VaultModelTests : IDisposable
{
    readonly VaultFixture f = new();
    public void Dispose() => f.Dispose();

    [Fact]
    public void ListsGroupsThenHostsDirectlyInTheOpenGroup()
    {
        var prod = f.Group("Production");
        var web = f.Group("Web", prod.Id);
        f.Host("db", groupId: prod.Id);
        f.Host("web-1", groupId: web.Id);
        f.Host("laptop");

        var top = f.Vault.Listing(null, "");
        Assert.Equal(["Production"], top.Groups.Select(g => g.Name));
        Assert.Equal(["laptop"], top.Hosts.Select(h => h.Label));

        var inProd = f.Vault.Listing(prod.Id, "");
        Assert.Equal(["Web"], inProd.Groups.Select(g => g.Name));
        Assert.Equal(["db"], inProd.Hosts.Select(h => h.Label));
        Assert.Equal("2 Hosts", f.Vault.GroupSubtitle(prod.Id!));
        Assert.Equal("1 Host", f.Vault.GroupSubtitle(web.Id!));
    }

    [Fact]
    public void ASearchLooksThroughTheSubtreeAndShowsHostsOnly()
    {
        var prod = f.Group("Production");
        var web = f.Group("Web", prod.Id);
        f.Host("web-1", "10.0.0.1", web.Id);
        f.Host("web-2", "10.0.0.2");
        var listing = f.Vault.Listing(prod.Id, "web");
        Assert.Empty(listing.Groups);
        Assert.Equal(["web-1"], listing.Hosts.Select(h => h.Label));
        Assert.Equal(2, f.Vault.Listing(null, "web").Hosts.Count);
    }

    [Fact]
    public void SearchMatchesTheUsernameAndEveryWord()
    {
        var root = f.Identity("root");
        f.Host("db", "db.example.com", identityId: root.Id);
        f.Host("web", "web.example.com");
        Assert.Equal(["db"], f.Vault.Listing(null, "root example").Hosts.Select(h => h.Label));
        Assert.Empty(f.Vault.Listing(null, "root nothing").Hosts);
    }

    [Fact]
    public void TagFilterKeepsHostsWithAnyChosenTag()
    {
        f.Host("a", tags: ["nginx"]);
        f.Host("b", tags: ["db"]);
        f.Host("c");
        Assert.Equal(["db", "nginx"], f.Vault.AllTags);
        var listing = f.Vault.Listing(null, "", new HashSet<string> { "nginx", "db" });
        Assert.Equal(["a", "b"], listing.Hosts.Select(h => h.Label));
    }

    [Fact]
    public void SortsNamesTheWayFinderDoes()
    {
        f.Host("web-10");
        f.Host("web-2");
        f.Host("Alpha");
        Assert.Equal(["Alpha", "web-2", "web-10"], f.Vault.Listing(null, "").Hosts.Select(h => h.Label));
        Assert.Equal(["web-10", "web-2", "Alpha"], f.Vault.Listing(null, "", sort: HostSort.NameDescending).Hosts.Select(h => h.Label));
    }

    [Fact]
    public void BreadcrumbsGoFromTheTopDown()
    {
        var a = f.Group("A");
        var b = f.Group("B", a.Id);
        var c = f.Group("C", b.Id);
        Assert.Equal(["A", "B", "C"], f.Vault.GroupPath(c.Id).Select(g => g.Name));
        Assert.Empty(f.Vault.GroupPath(null));
    }

    [Fact]
    public void AHostInheritsTheNearestGroupIdentity()
    {
        var deploy = f.Identity("deploy");
        var prod = f.Group("Production", identityId: deploy.Id);
        var web = f.Group("Web", prod.Id);
        var host = f.Host("web-1", groupId: web.Id);
        Assert.Equal("deploy", f.Vault.ResolvedIdentity(host)?.Username);
        Assert.Equal("ssh, deploy", f.Vault.Subtitle(host));
        var telnet = f.Vault.Host(f.Vault.Save(host with { Protocol = "telnet" }))!;
        Assert.Equal("telnet", f.Vault.Subtitle(telnet));
    }

    [Fact]
    public void ReloadRaisesChangedAndKeepsHostsInTheSharedCollection()
    {
        var raised = 0;
        f.Vault.Changed += (_, _) => raised++;
        f.Host("one");
        Assert.True(raised > 0);
        Assert.Single(f.Vault.Hosts);
        f.Vault.Delete(f.Vault.Hosts[0].Id!);
        Assert.Empty(f.Vault.Hosts);
    }

    [Fact]
    public void OnLocalChangeRunsAfterEveryEdit()
    {
        var nudges = 0;
        f.Vault.OnLocalChange = () => nudges++;
        var host = f.Host("one");
        f.Vault.Delete(host.Id!);
        Assert.Equal(2, nudges);
    }

    [Fact]
    public void ABatchReloadsOnceEvenWhenItFails()
    {
        var nudges = 0;
        f.Vault.OnLocalChange = () => nudges++;
        Assert.ThrowsAny<Exception>(() => f.Vault.Batch(core =>
        {
            core.SaveHost(Drafts.Host() with { Label = "a", Address = "192.0.2.5" });
            throw new InvalidOperationException("stop");
        }));
        Assert.Equal(1, nudges);
        Assert.Single(f.Vault.Hosts);
    }

    [Fact]
    public void StartupInputRunsTheHostsSnippet()
    {
        var snippet = f.Vault.Save(Drafts.Snippet() with { Label = "update", Script = "apt update\napt upgrade\n" });
        var host = f.Vault.Host(f.Vault.Save(Drafts.Host() with { Label = "x", Address = "192.0.2.9", StartupSnippetId = snippet }))!;
        Assert.Equal("apt update\rapt upgrade\r"u8.ToArray(), f.Vault.StartupInput(host.Id!));
    }

    [Fact]
    public void ConnectOpensATerminalTabThroughThePool()
    {
        var dir = Directory.CreateTempSubdirectory("nk-app-").FullName;
        var app = new AppModel(new AppEnvironment { DataDirectory = dir, SecretStore = new MemorySecretStore() });
        try
        {
            var host = f.Host("web");
            var tab = app.ConnectHost(host);
            Assert.Equal(TabKind.Terminal, tab.Kind);
            Assert.Equal("web", tab.Title);
            Assert.IsType<TerminalTabModel>(tab.Content);
            Assert.Same(tab, app.Tabs.Selected);

            // InitVault wired the palette and the vault switcher to the vault area.
            string? asked = null;
            app.VaultSectionRequested += s => asked = s;
            app.Palette.ShowVaultSection!("keychain");
            Assert.Equal("keychain", asked);
            Assert.NotNull(app.VaultSwitcher.Select);
            Assert.Null(app.Palette.QuickConnect!("user@host.example.com")); // no terminal hook yet
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void TeamVaultsScopeWhatIsShown()
    {
        var a = f.Host("personal-host");
        var b = f.Host("team-host");
        var directory = new FakeDirectory
        {
            Vaults = [new VaultRecord("p", null, "owner", true, true), new VaultRecord("t", "Ops", "read_only", false, false)],
            Items = { [b.Id!] = "t" },
        };
        f.Vault.Directory = directory;
        f.Vault.Preferences = new VaultPreferences(null);
        f.Vault.ReloadVaults();
        Assert.True(f.Vault.HasTeamVaults);
        Assert.Equal(["personal-host"], f.Vault.Hosts.Select(h => h.Label));
        f.Vault.SelectVault("t");
        Assert.Equal(["team-host"], f.Vault.Hosts.Select(h => h.Label));
        Assert.True(f.Vault.IsViewReadOnly);
        Assert.Null(directory.Default); // a read-only vault takes no new items
        Assert.Equal("Ops", VaultModel.Title(f.Vault.SelectedVault!));
        Assert.NotNull(f.Vault.Host(a.Id)); // lookups still see every vault
    }

    sealed class FakeDirectory : IVaultDirectory
    {
        public VaultRecord[] Vaults = [];
        public Dictionary<string, string> Items = [];
        public string? Default;
        public VaultRecord[] ListVaults() => Vaults;
        public string? ItemVault(string itemId) => Items.GetValueOrDefault(itemId);
        public void SetDefaultVault(string? vaultId) => Default = vaultId;
    }
}
