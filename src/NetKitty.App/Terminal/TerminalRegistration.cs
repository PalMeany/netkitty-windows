using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NetKitty.App.Settings;
using NetKitty.App.Shell;
using NetKitty.App.Teams;
using NetKitty.Logic.Settings;
using NetKitty.Logic.Shell;
using NetKitty.Logic.Terminal;
using NetKitty.Logic.Vault;

namespace NetKitty.App.Terminal;

/// Hooks the terminal into the shell, Settings, Teams and Vaults when the app loads, so no
/// other area's file has to name the terminal's views. Owner: terminal.
static class TerminalRegistration
{
#pragma warning disable CA2255 // the app's own module: this is where areas plug in
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Register()
    {
        MainWindow.ViewFactories[typeof(TerminalTabModel)] = (content, _) => TerminalView.For((TerminalTabModel)content);
        SettingsWindow.PageFactories[SettingsPage.Terminal] = _ => new TerminalSettingsView(TerminalSettingsView.Part.Terminal);
        SettingsWindow.PageFactories[SettingsPage.AI] = _ => new TerminalSettingsView(TerminalSettingsView.Part.Ai);
        MainWindow.TabMenuExtensions.Add(TabMenu);
        VaultSwitcher.JoinSharedSession = () =>
        {
            if (App.MainWindow?.Content?.XamlRoot is { } root) _ = MultiplayerDialogs.ShowJoin(root);
        };

        // The vault's hooks reach the app model when they run: it does not exist yet here.
        VaultHooks.QuickConnect = target => App.Model.QuickConnect(target);
        VaultHooks.OpenSerial = serial => App.Model.Terminal.OpenTerminal(serial.Id ?? "", serial.Label);
        VaultHooks.OpenSerialPort = settings =>
            App.Model.Terminal.OpenTerminal(App.Model.Pool.RegisterSerial(settings, settings.Path), settings.Path);
        if (OperatingSystem.IsWindows())
        {
            ConnectionPool.DefaultLocalShell = ConnectionPool.PseudoConsole;
            VaultHooks.OpenLocalTerminal = () => App.Model.OpenLocalTerminal();
        }
        VaultHooks.RunSnippet = (script, hosts) => App.Model.Terminal.RunScript(script, hosts);
        VaultHooks.TerminalThemes = () => TerminalTheme.Catalog.Select(t => (t.Id, t.Name)).ToList();
        VaultHooks.ForwardHostKeyVerifier = () => new DialogPrompts();
        VaultHooks.ForwardAuthPrompter = () => new DialogPrompts();
    }

    /// Split, broadcast, sharing and saving, on a terminal tab's menu in the title bar.
    static IEnumerable<MenuFlyoutItemBase> TabMenu(TabItem item, NetKitty.Logic.App.AppModel app)
    {
        if (item.Content is not TerminalTabModel tab || tab.Panes.Count == 0) yield break;
        MenuFlyoutItem Item(string text, string glyph, string id, Action run, bool enabled = true)
        {
            var menu = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
            AutomationProperties.SetAutomationId(menu, id);
            menu.Click += (_, _) => run();
            return menu;
        }
        void Select() => app.Tabs.Selected = item;
        yield return new MenuFlyoutSeparator();
        yield return Item("Split Right", "", "tabSplitRight", () => { Select(); tab.SplitFocused(NetKitty.Logic.Workspace.SplitAxis.Horizontal); });
        yield return Item("Split Down", "", "tabSplitDown", () => { Select(); tab.SplitFocused(NetKitty.Logic.Workspace.SplitAxis.Vertical); });
        yield return Item("Split with Host…", "", "tabSplitWithHost", () => { Select(); app.Commands.Perform(ShortcutAction.SplitWithHost); });
        yield return Item(tab.Broadcast ? "Stop Broadcast" : "Broadcast Input", "", "tabBroadcast",
            () => tab.Broadcast = !tab.Broadcast, tab.IsSplit);
        yield return Item("Save as Workspace…", "", "tabSaveWorkspace", () => { Select(); app.Terminal.RequestSaveWorkspace(tab); });
        yield return new MenuFlyoutSeparator();
        var sharing = app.Terminal.Multiplayer.ShareFor(tab.Focused.Id) is { IsOver: false };
        yield return Item(sharing ? "Sharing…" : "Share Session…", "", "tabShareSession", () =>
        {
            if (App.MainWindow?.Content?.XamlRoot is { } root) _ = MultiplayerDialogs.ShowShare(root, tab.Focused);
        }, !tab.Focused.IsViewer && tab.Focused.IsLive);
    }
}
