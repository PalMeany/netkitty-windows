using System.Text;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Terminal;
using Xunit;

namespace NetKitty.Tests.Terminal;

public class SnippetTests
{
    internal static SnippetRecord Snippet(string label = "", string script = "", string[]? tags = null, string? id = null) =>
        new(Id: id, Label: label, Script: script, Tags: tags ?? [], ReadOnly: false, ExtraJson: "", TargetHostIds: []);

    static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public void PastingLeavesTheLastLineOpen()
    {
        Assert.Equal(Utf8("ls -la"), SnippetText.Bytes("ls -la\n", run: false));
        Assert.Equal(Utf8("cd /srv\rls"), SnippetText.Bytes("cd /srv\r\nls\n\n", run: false));
    }

    [Fact]
    public void RunningPressesReturnOnce()
    {
        Assert.Equal(Utf8("uptime\r"), SnippetText.Bytes("uptime", run: true));
        Assert.Equal(Utf8("a\rb\r"), SnippetText.Bytes("a\nb\n", run: true));
    }

    [Fact]
    public void FilterMatchesEveryWordAcrossFields()
    {
        var a = Snippet("Disk usage", "df -h", ["ops"]);
        var b = Snippet("Restart nginx", "sudo systemctl restart nginx");
        Assert.Equal(2, SnippetText.Filter([a, b], "").Count);
        Assert.Equal(["Disk usage"], SnippetText.Filter([a, b], "OPS df").Select(s => s.Label));
        Assert.Equal(["Restart nginx"], SnippetText.Filter([a, b], "systemctl").Select(s => s.Label));
        Assert.Empty(SnippetText.Filter([a, b], "zzz"));
    }

    [Fact]
    public void LiveTargetsDropDeletedHostsAndRepeats()
    {
        var web = TestData.Host("web", "192.0.2.1") with { Id = "web" };
        var db = TestData.Host("db", "192.0.2.2") with { Id = "db" };
        Assert.Equal(["db", "web"], SnippetText.LiveTargets(["db", "gone", "web", "db"], [web, db]));
        Assert.Empty(SnippetText.LiveTargets([], [web]));
        Assert.Empty(SnippetText.LiveTargets(null, [web]));
    }

    [Fact]
    public void PreviewIsTheFirstLine()
    {
        Assert.Equal("echo hi", SnippetText.Preview("  echo hi  \necho bye"));
        Assert.Equal("echo", SnippetText.Preview("\n\necho"));
        Assert.Equal("xxxxxxxxx…", SnippetText.Preview(new string('x', 100), limit: 10));
    }

    [Fact]
    public void TitleFallsBackToTheScript()
    {
        Assert.Equal("Uptime", SnippetText.Title(Snippet("Uptime", "uptime")));
        Assert.Equal("uptime -p", SnippetText.Title(Snippet("", "uptime -p\nw")));
    }

    [Fact]
    public void HistoryIsNewestFirstWithoutRepeats()
    {
        var clock = DateTimeOffset.FromUnixTimeSeconds(0);
        var history = new CommandHistory(() => clock);
        var changes = 0;
        history.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(CommandHistory.Entries)) changes++; };
        history.Record("ls", "web");
        history.Record("uptime", "web");
        history.Record(" ls \n", "db");
        history.Record("   ", "db");
        Assert.Equal(["ls", "uptime"], history.Entries.Select(e => e.Command));
        Assert.Equal("db", history.Entries[0].HostLabel);
        Assert.Equal(clock, history.Entries[0].Date);
        Assert.Equal(3, changes);
        Assert.Equal(["uptime"], history.Matching("UP").Select(e => e.Command));
        Assert.Equal(2, history.Matching(" ").Count);
        for (var n = 0; n < CommandHistory.Limit + 5; n++) history.Record($"c{n}", "x");
        Assert.Equal(CommandHistory.Limit, history.Entries.Count);
        history.Clear();
        Assert.Empty(history.Entries);
    }
}

public class SnippetPackageTests
{
    static SnippetRecord Make(string label, string? package) =>
        SnippetTests.Snippet(label, id: label).WithPackage(package);

    [Fact]
    public void PackageLivesInExtraJsonAndKeepsOtherFields()
    {
        var snippet = SnippetTests.Snippet();
        Assert.Null(snippet.Package());
        snippet = snippet.WithPackage("  Deploy ");
        Assert.Equal("Deploy", snippet.Package());
        snippet = snippet with { ExtraJson = """{"futureField":1,"netkittyPackage":"Deploy"}""" };
        snippet = snippet.WithPackage("Ops");
        Assert.Contains("futureField", snippet.ExtraJson);
        Assert.Equal("Ops", snippet.Package());
        snippet = snippet.WithPackage(null);
        Assert.Equal("""{"futureField":1}""", snippet.ExtraJson);
        snippet = (snippet with { ExtraJson = "" }).WithPackage("");
        Assert.Equal("", snippet.ExtraJson);
    }

    [Fact]
    public void KeysAreWrittenSortedAndNamesStayReadable()
    {
        var snippet = SnippetTests.Snippet() with { ExtraJson = """{"z":true,"a":[1,2]}""" };
        Assert.Equal("""{"a":[1,2],"netkittyPackage":"Деплой","z":true}""", snippet.WithPackage("Деплой").ExtraJson);
    }

    [Fact]
    public void GroupedPutsLooseSnippetsFirst()
    {
        var groups = SnippetText.Grouped([Make("a", "ops"), Make("b", null), Make("c", "Deploy"), Make("d", "ops")]);
        Assert.Equal([null, "Deploy", "ops"], groups.Select(g => g.Package));
        Assert.Equal(["a", "d"], groups[^1].Snippets.Select(s => s.Label));
        Assert.Equal(["Deploy", "ops"], SnippetText.Packages([Make("a", "ops"), Make("d", "ops"), Make("c", "Deploy")]));
    }

    [Fact]
    public void GroupedFollowsTheSortWithNumbersByValue()
    {
        var snippets = new[] { Make("web-10", "p2"), Make("web-2", "p2"), Make("x", "p10"), Make("y", null) };
        var ascending = SnippetText.Grouped(snippets);
        Assert.Equal([null, "p2", "p10"], ascending.Select(g => g.Package));
        Assert.Equal(["web-2", "web-10"], ascending[1].Snippets.Select(s => s.Label));
        var descending = SnippetText.Grouped(snippets, descending: true);
        Assert.Equal([null, "p10", "p2"], descending.Select(g => g.Package));
        Assert.Equal(["web-10", "web-2"], descending[2].Snippets.Select(s => s.Label));
    }

    [Fact]
    public void EqualNamesKeepAStableOrderByID()
    {
        var a = SnippetTests.Snippet("same", id: "b");
        var b = SnippetTests.Snippet("same", id: "a");
        Assert.Equal(["a", "b"], SnippetText.Grouped([a, b])[0].Snippets.Select(s => s.Id));
    }
}

public class TerminalExtraFieldsTests
{
    [Fact]
    public void HostThemeOverridesTheDefaultOnlyWhenItExists()
    {
        var host = TestData.Host("web", "192.0.2.1");
        Assert.Null(host.TerminalThemeId());
        var other = TerminalTheme.Catalog.First(t => t.Id != TerminalTheme.DefaultDarkId);
        host = host.WithTerminalThemeId(other.Id);
        Assert.Equal(other.Id, host.TerminalThemeId());
        var settings = new TerminalSettings(new MemoryPreferenceStore()) { ThemeId = TerminalTheme.DefaultDarkId };
        Assert.Equal(other.Id, settings.Theme(true, host.TerminalThemeId()).Id);
        Assert.Equal(TerminalTheme.DefaultDarkId, settings.Theme(true, "gone").Id);
        Assert.Equal(TerminalTheme.DefaultDarkId, settings.Theme(true, null).Id);
        Assert.Null(host.WithTerminalThemeId(" ").TerminalThemeId());
    }

    [Fact]
    public void BrokenJsonIsReadAsEmpty()
    {
        var host = TestData.Host("web", "192.0.2.1") with { ExtraJson = "not json" };
        Assert.Null(host.TerminalThemeId());
        Assert.Equal("dracula", host.WithTerminalThemeId("dracula").TerminalThemeId());
    }
}
