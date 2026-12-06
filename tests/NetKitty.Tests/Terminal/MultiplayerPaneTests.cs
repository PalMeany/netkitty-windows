using System.Text;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Terminal;
using Xunit;

namespace NetKitty.Tests.Terminal;

/// Sharing a pane and watching one, through the hub, with the core's multiplayer faked.
public class MultiplayerPaneTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("nk-mp-").FullName;
    public void Dispose() => Directory.Delete(dir, true);

    (TerminalHub Hub, FakeConnector Connector, FakeMultiplayerBackend Backend, List<TerminalTabModel> Shown) MakeHub()
    {
        var connector = new FakeConnector();
        var vault = new FakeVault();
        vault.HostList.Add(TestData.Host("web-1", "192.0.2.10") with { Id = "h1" });
        var pool = new ConnectionPool { Connector = connector, Vault = vault };
        var hub = new TerminalHub(pool, new TerminalEnvironment(dir, new MemoryPreferenceStore()), new MemorySecretStore(), () => null);
        var backend = new FakeMultiplayerBackend();
        hub.Multiplayer.Backend = backend;
        var shown = new List<TerminalTabModel>();
        hub.ShowTab = shown.Add;
        return (hub, connector, backend, shown);
    }

    [Fact]
    public void ASharedPaneSendsItsOutputAndTakesViewersKeys() => UiLoop.Run(async () =>
    {
        var (hub, connector, backend, _) = MakeHub();
        var tab = hub.OpenTerminal("h1", "web-1");
        await UiLoop.Until(() => tab.IsLive);
        var share = await hub.StartSharing(tab.Focused, new ShareSettings());
        Assert.True(share.IsLive);
        Assert.Equal(backend.Session.ShareLink, share.Link);

        var channel = connector.Links[0].Channels[0];
        channel.Output.OnOutput(Encoding.UTF8.GetBytes("top\r\n"));
        await UiLoop.Until(() => backend.Session.Output.Any(b => Encoding.UTF8.GetString(b).Contains("top")));

        share.WriteToShell!(Encoding.UTF8.GetBytes("q"));
        await UiLoop.Until(() => channel.WrittenText == "q");

        tab.CloseAll();
        Assert.True(share.IsOver);
        Assert.True(backend.Session.Stopped);
    });

    [Fact]
    public void JoiningOpensAWatchOnlyTab() => UiLoop.Run(async () =>
    {
        var (hub, _, backend, shown) = MakeHub();
        Assert.Null(hub.JoinShared(new MultiplayerTarget.Link("https://sync.example/terminal-share#s.j.k")));
        var tab = Assert.Single(shown);
        var pane = tab.Focused;
        Assert.True(pane.IsViewer);
        var screen = new FakeScreen();
        pane.Screen.Attach(screen);
        await UiLoop.Until(() => backend.Delegate is not null);
        backend.Delegate!.OnReady("p1", false);
        backend.Delegate.OnResize(120, 40);
        backend.Delegate.OnOutput(Encoding.UTF8.GetBytes("owner$ "));
        await UiLoop.Until(() => screen.Text.EndsWith("owner$ ") && pane.FixedSize == (120, 40));
        Assert.True(pane.IsLive);

        pane.SendText("rm -rf /");
        Assert.Empty(backend.Session.Input); // not allowed to type
        Assert.Null(tab.Snapshot()); // a watched session does not reopen

        backend.Delegate.OnEnded("The owner stopped sharing.");
        await UiLoop.Until(() => pane.Phase is SessionPhase.Ended);
        Assert.Contains("The owner stopped sharing.", screen.Text);
    });
}
