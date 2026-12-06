using NetKitty.Logic.App;
using NetKitty.Logic.Shell;
using NetKitty.Logic.Sftp;
using NetKitty.Logic.Terminal;
using Xunit;

namespace NetKitty.Tests.Terminal;

/// The terminal's commands as the shell's keys and palette reach them.
public class TerminalCommandsTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("nk-cmd-").FullName;
    public void Dispose() => Directory.Delete(dir, true);

    AppModel App()
    {
        var app = new AppModel(new AppEnvironment { DataDirectory = dir, SecretStore = new MemorySecretStore() });
        var vault = new FakeVault();
        vault.HostList.Add(TestData.Host("web-1", "192.0.2.10") with { Id = "h1" });
        vault.HostList.Add(TestData.Host("db", "192.0.2.11") with { Id = "h2" });
        app.Pool.Vault = vault;
        app.Pool.Connector = new FakeConnector();
        return app;
    }

    [Fact]
    public void SplitCloseDuplicateAndReopen()
    {
        var app = App();
        UiLoop.Run(async () =>
        {
            Assert.False(app.Commands.CanPerform(ShortcutAction.SplitRight), "no terminal tab yet");
            var tab = app.Terminal.OpenTerminal("h1", "web-1");
            await UiLoop.Until(() => tab.IsLive);
            Assert.True(app.Commands.TryHandle(new KeyCombo("=", KeyModifiers.Alt | KeyModifiers.Shift), inTerminal: true));
            Assert.Equal(2, tab.Panes.Count);
            Assert.Equal("web-1 +1", app.Tabs.Selected!.Title);

            app.Commands.Perform(ShortcutAction.Broadcast);
            Assert.True(tab.Broadcast);
            app.Commands.Perform(ShortcutAction.CloseTab);
            Assert.Single(tab.Panes);
            Assert.Contains(app.Tabs.Items, i => ReferenceEquals(i.Content, tab));

            app.Commands.Perform(ShortcutAction.DuplicateTab);
            var copy = (TerminalTabModel)app.Tabs.Selected!.Content!;
            Assert.NotSame(tab, copy);
            Assert.Equal("web-1", copy.Title);

            Assert.False(app.Commands.CanPerform(ShortcutAction.ReopenClosedTab));
            await app.Tabs.Close(app.Tabs.Selected!);
            Assert.True(app.Commands.CanPerform(ShortcutAction.ReopenClosedTab));
            app.Commands.Perform(ShortcutAction.ReopenClosedTab);
            Assert.Equal(2, app.Tabs.Items.Count(i => i.Kind == TabKind.Terminal));

            app.Commands.Perform(ShortcutAction.BiggerText);
            Assert.Equal(15, app.Terminal.Settings.FontSize);
            app.Commands.Perform(ShortcutAction.SidePanel);
            Assert.True(app.Terminal.Panel.IsOpen);
        });
    }

    [Fact]
    public void SftpUsesTheTerminalsConnectionWhenOneIsUp()
    {
        var app = App();
        UiLoop.Run(async () =>
        {
            var asked = 0;
            var connector = new PoolSftpConnector(app.Pool, () => { asked++; return null; });
            await Assert.ThrowsAnyAsync<Exception>(() => connector.OpenAsync("h1", CancellationToken.None));
            Assert.Equal(1, asked); // nothing up: the SFTP tab's own connection
        });
    }

    [Fact]
    public void TerminalPreferencesGoToTheAppsStore()
    {
        var app = App();
        UiLoop.Run(() =>
        {
            app.Terminal.Settings.FontSize = 20;
            Assert.Equal(20, app.Preferences.GetDouble(TerminalSettings.Keys.FontSize));
            return Task.CompletedTask;
        });
    }
}
