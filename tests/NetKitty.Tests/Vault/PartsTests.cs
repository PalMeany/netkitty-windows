using NetKitty.Core.Ffi;
using NetKitty.Logic.Forwards;
using NetKitty.Logic.Vault;
using Xunit;

namespace NetKitty.Tests.Vault;

public class PartsTests
{
    [Fact]
    public void NaturalOrder() =>
        Assert.Equal(["a", "B", "web-2", "web-10", "Web-11"],
            new[] { "web-10", "B", "Web-11", "a", "web-2" }.OrderBy(s => s, NaturalComparer.Instance));

    [Fact]
    public void ExtraFieldsKeepOtherKeys()
    {
        var json = ExtraFields.Setting("b", "2", "{\"z\":1}");
        Assert.Equal("{\"b\":\"2\",\"z\":1}", json);
        Assert.Equal("2", ExtraFields.String("b", json));
        Assert.Equal("{\"z\":1}", ExtraFields.Setting("b", " ", json));
        Assert.Equal("", ExtraFields.Setting("z", null, "{\"z\":\"x\"}"));
        Assert.Null(ExtraFields.String("b", "not json"));
    }

    [Fact]
    public void UntrustedTextDropsControlsAndOverrides()
    {
        Assert.Equal("evil txt.exe", UntrustedText.SingleLine("evil‮ txt.exe\u001b", 100));
        Assert.Equal("a⟦U+202E⟧b", UntrustedText.Visible("a‮b"));
        Assert.Equal("a b", UntrustedText.SingleLine("a\nb", 10));
    }

    [Theory]
    [InlineData("ubuntu-web", HostOS.Ubuntu)]
    [InlineData("db", HostOS.Generic)]
    [InlineData("archive", HostOS.Generic)]
    [InlineData("windows-box", HostOS.Windows)]
    [InlineData("freebsd14", HostOS.Freebsd)]
    public void GuessesTheSystem(string label, HostOS os) => Assert.Equal(os, HostOSGuess.Guess(label));

    [Fact]
    public void ProxyFormFillsPortsAndWaitsWhenHalfTyped()
    {
        var form = new ProxyForm().Choose(ProxyKind.Socks5);
        Assert.Equal("1080", form.Port);
        Assert.Equal("Enter the proxy’s address.", form.Problem);
        var saved = new HostProxyRecord("http", "old", 8080);
        Assert.Same(saved, form.Resolved(saved));
        form = form.Choose(ProxyKind.Http) with { Host = "proxy" };
        Assert.Equal("8080", form.Port);
        Assert.Equal(new HostProxyRecord("http", "proxy", 8080), form.Record);
        Assert.Null(form.Choose(ProxyKind.None).Record);
        var other = new ProxyForm(new HostProxyRecord("socks4", "x", 1));
        Assert.Equal(ProxyKind.Other, other.Kind);
        Assert.Equal("socks4", other.Record!.Kind);
    }

    [Fact]
    public void EnvRowsSaveOnlyGoodNames()
    {
        Assert.True(EnvVarRow.IsValidName("_A1"));
        Assert.False(EnvVarRow.IsValidName("1A"));
        Assert.False(EnvVarRow.IsValidName("A-B"));
        var rows = new[] { new EnvVarRow() with { Name = " LANG ", Value = "C" }, new EnvVarRow() with { Value = "x" }, new EnvVarRow() };
        Assert.Equal("Give this value a name.", rows[1].Problem);
        Assert.Null(rows[2].Problem);
        Assert.Equal(["LANG"], EnvVarRow.Records(rows).Select(r => r.Name));
    }

    [Fact]
    public void RouteFollowsTheFirstJumpsOwnJumpsAndFindsLoops()
    {
        var hosts = new Dictionary<string, HostRecord>
        {
            ["a"] = Drafts.Host() with { Id = "a", Label = "A", JumpHostIds = ["b"] },
            ["b"] = Drafts.Host() with { Id = "b", Label = "B", Proxy = new HostProxyRecord("socks5", "p", 1080) },
            ["c"] = Drafts.Host() with { Id = "c", Label = "C", JumpHostIds = ["c2"] },
            ["c2"] = Drafts.Host() with { Id = "c2", Label = "C2", JumpHostIds = ["c"] },
        };
        var route = HostRoute.Resolve(["a"], "dest", null, id => hosts.GetValueOrDefault(id), _ => true);
        Assert.Null(route.Problem);
        Assert.Equal(["B", "A"], route.Hops.Select(h => h.Label));
        Assert.Equal("p", route.Proxy?.Host);
        Assert.Contains("loops", HostRoute.Resolve(["c"], "dest", null, id => hosts.GetValueOrDefault(id), _ => true).Problem);
        Assert.Equal("Jump host 1 no longer exists.", HostRoute.Resolve(["gone"], null, null, id => hosts.GetValueOrDefault(id), _ => true).Problem);
        Assert.Contains("has no username", HostRoute.Resolve(["b"], null, null, id => hosts.GetValueOrDefault(id), _ => false).Problem);
    }

    [Fact]
    public void BackspaceAndCharsetKeepUnknownValues()
    {
        Assert.Null(BackspaceMode.From(null).Stored);
        Assert.Equal("ctrl_h", BackspaceMode.ControlH.Stored);
        Assert.Equal("weird (not known here)", BackspaceMode.From("weird").Title);
        Assert.Null(Charsets.Stored("UTF-8"));
        Assert.Equal("Cyrillic (KOI8-R)", Charsets.Title("koi8-r"));
    }

    [Fact]
    public void SnippetsGroupByPackageAndSendLines()
    {
        var a = Drafts.Snippet() with { Id = "1", Label = "b", Script = "x" };
        var b = (Drafts.Snippet() with { Id = "2", Label = "a", Script = "y" }).WithPackage("Ops");
        var c = Drafts.Snippet() with { Id = "3", Label = "", Script = "uptime\nmore" };
        var groups = SnippetText.Grouped([a, b, c]);
        Assert.Equal([null, "Ops"], groups.Select(g => g.Package));
        Assert.Equal(["b", "uptime"], groups[0].Snippets.Select(SnippetText.Title));
        Assert.Equal("ls\rpwd"u8.ToArray(), SnippetText.Bytes("ls\r\npwd\n", run: false));
        Assert.Equal(["h1"], SnippetText.LiveTargets(["h1", "gone", "h1"], [Drafts.Host() with { Id = "h1" }]));
    }

    [Fact]
    public void ForwardProblemsAndRoutes()
    {
        Assert.Equal("Give the rule a label.", ForwardForm.Problem(ForwardKind.Local, "", "h", "127.0.0.1", "80", "db", "5432"));
        Assert.Equal("A SOCKS proxy has no password, so keep it on 127.0.0.1.",
            ForwardForm.Problem(ForwardKind.Dynamic, "s", "h", "0.0.0.0", "1080", "", ""));
        Assert.Null(ForwardForm.Problem(ForwardKind.Dynamic, "s", "h", "localhost", "1080", "", ""));
        Assert.Equal("The destination port is a number from 1 to 65535.",
            ForwardForm.Problem(ForwardKind.Remote, "r", "h", "0.0.0.0", "9000", "localhost", "0"));
        var rule = Drafts.Forward("h") with { Label = "db", BindPort = 5432, DestAddress = "db.internal", DestPort = 5432 };
        Assert.Equal("127.0.0.1:5432 → db.internal:5432", ForwardForm.Route(rule));
        var diagram = ForwardWizard.Diagram(ForwardKind.Remote, "bastion", "0.0.0.0", "9000", "localhost", "3000");
        Assert.False(diagram.FlowsRight);
        Assert.Equal("Listens on 0.0.0.0:9000", diagram.Nodes[2].Caption);
        Assert.StartsWith("bastion listens on 0.0.0.0:9000.", diagram.Spoken);
    }
}

public class SerialFormTests : IDisposable
{
    readonly VaultFixture f = new();
    public void Dispose() => f.Dispose();

    [Fact]
    public void SavesASerialHostAndKeepsWhatItDoesNotEdit()
    {
        var form = new SerialForm { Path = @"\\.\COM3", BaudRate = 115200 };
        Assert.True(form.IsValid);
        Assert.Equal("COM3", form.ResolvedLabel);
        var id = f.Vault.Save(form.Record(groupId: null));
        var saved = f.Vault.SerialHost(id)!;
        Assert.Equal("serial, 115200 8N1", saved.Subtitle());
        var edited = new SerialForm(saved with { Notes = "rack 4" }) { Parity = "even", Label = "Switch" };
        f.Vault.Save(edited.Record(saved with { Notes = "rack 4" }));
        saved = f.Vault.SerialHost(id)!;
        Assert.Equal(("Switch", "rack 4", "even"), (saved.Label, saved.Notes, saved.Parity));
        Assert.Single(f.Vault.Listing(null, "").Serials);
        Assert.False(new SerialForm { Path = "COM1", DataBits = 9 }.IsValid);
        Assert.Equal([300u, 9600u, 250000u], SerialForm.BaudChoices([9600, 300], 250000));
        Assert.Equal("usbserial-1410", SerialForm.ShortName("/dev/cu.usbserial-1410"));
    }
}
