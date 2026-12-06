using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NetKitty.App.Shell;
using NetKitty.Logic.App;
using NetKitty.Logic.Teams;

namespace NetKitty.App.Teams;

/// The chevron beside the Vaults tab, as in Termius: Personal and every team vault, and a
/// way to Teams. Shown once there are team vaults or an account.
public sealed class VaultSwitcher : Button
{
    /// "Join Shared Session…" in the menu, when the terminal area sets it (multiplayer is its).
    public static Action? JoinSharedSession { get; set; }

    readonly AppModel app;

    public VaultSwitcher(AppModel app)
    {
        this.app = app;
        Style = Form.Style("NkIconButtonStyle");
        Width = 24;
        Content = new FontIcon { Glyph = "", FontSize = 10 };
        AutomationProperties.SetName(this, "Choose Vault");
        AutomationProperties.SetAutomationId(this, "vaultSwitcher");
        Click += (_, _) => ShowMenu();
        app.PropertyChanged += OnChanged;
        app.VaultSwitcher.PropertyChanged += OnChanged;
        Update();
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => DispatcherQueue.TryEnqueue(Update);

    void Update()
    {
        var switcher = app.VaultSwitcher;
        Visibility = switcher.HasTeamVaults || app.IsSignedIn ? Visibility.Visible : Visibility.Collapsed;
        var selected = switcher.Vaults.FirstOrDefault(v => v.Id == switcher.SelectedId);
        ToolTipService.SetToolTip(this, selected is null ? "Vaults and teams" : $"Showing {VaultSwitcherModel.Title(selected)}");
    }

    void ShowMenu()
    {
        var switcher = app.VaultSwitcher;
        var menu = new MenuFlyout();
        if (switcher.HasTeamVaults)
        {
            foreach (var vault in switcher.Vaults)
            {
                var item = new ToggleMenuFlyoutItem
                {
                    Text = VaultSwitcherModel.Title(vault) + (vault.Writable ? "" : " (read only)"),
                    IsChecked = vault.Id == switcher.SelectedId,
                };
                var id = vault.Id;
                item.Click += async (_, _) =>
                {
                    try { switcher.Choose(id); }
                    catch (Exception error) { await Dialogs.Inform(XamlRoot, "Can’t switch vaults", error.DisplayMessage()); }
                };
                AutomationProperties.SetAutomationId(item, "vault-" + vault.Id);
                menu.Items.Add(item);
            }
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        var teams = new MenuFlyoutItem { Text = "Teams…" };
        teams.Click += (_, _) => App.ShowSettings("Teams");
        AutomationProperties.SetAutomationId(teams, "openTeams");
        menu.Items.Add(teams);
        if (JoinSharedSession is { } join)
        {
            var item = new MenuFlyoutItem { Text = "Join Shared Session…" };
            item.Click += (_, _) => join();
            AutomationProperties.SetAutomationId(item, "joinSharedSession");
            menu.Items.Add(item);
        }
        menu.ShowAt(this);
    }
}
