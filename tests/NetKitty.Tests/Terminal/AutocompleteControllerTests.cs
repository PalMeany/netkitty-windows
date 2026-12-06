using NetKitty.Logic.Terminal;
using Xunit;

namespace NetKitty.Tests.Terminal;

public class AutocompleteControllerTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("nk-ac-").FullName;
    public void Dispose() => Directory.Delete(dir, true);

    sealed class FakePage : IAutocompletePage
    {
        public LineReading? Line = new("$ ", "", false);
        public IReadOnlyList<AutocompleteSuggestion> Shown = [];
        public int Hides;
        public Task<LineReading?> ReadLine() => Task.FromResult(Line);
        public void ShowSuggestions(IReadOnlyList<AutocompleteSuggestion> suggestions, int selected, bool aiPending) => Shown = suggestions;
        public void HideSuggestions() { Shown = []; Hides++; }
    }

    [Fact]
    public void ACommandRunBeforeIsOfferedAndOnlyTheRestIsTyped() => UiLoop.Run(async () =>
    {
        var connector = new FakeConnector();
        var vault = new FakeVault();
        vault.HostList.Add(TestData.Host("web-1", "192.0.2.10") with { Id = "h1" });
        var pool = new ConnectionPool { Connector = connector, Vault = vault };
        var hub = new TerminalHub(pool, new TerminalEnvironment(dir, new MemoryPreferenceStore()), new MemorySecretStore(), () => null);
        hub.Autocomplete.Enabled = true;
        var tab = hub.OpenTerminal("h1", "web-1");
        await UiLoop.Until(() => tab.IsLive);
        var page = new FakePage();
        using var controller = new AutocompleteController(tab.Focused, hub, page);

        page.Line = new LineReading("user@web-1:~$ git status --short", "", false);
        controller.Typed("\r");
        await Task.Delay(20);

        page.Line = new LineReading("user@web-1:~$ git st", "", false);
        controller.Typed("t");
        await UiLoop.Until(() => page.Shown.Count > 0);
        Assert.Equal("git status --short", page.Shown[0].Text);
        controller.AcceptSelected();
        var channel = connector.Links[0].Channels[0];
        await UiLoop.Until(() => channel.WrittenText.EndsWith("atus --short"));
        Assert.Empty(page.Shown);

        // Esc keeps them away until the line changes.
        controller.Typed("x");
        await UiLoop.Until(() => page.Shown.Count > 0);
        controller.Dismiss();
        await controller.Refresh();
        Assert.Empty(page.Shown);

        // Full-screen programs get nothing.
        page.Line = new LineReading("git st", "", true);
        await controller.Refresh();
        Assert.Empty(page.Shown);

        hub.Autocomplete.Enabled = false;
        page.Line = new LineReading("$ git st", "", false);
        await controller.Refresh();
        Assert.Empty(page.Shown);
    });
}
