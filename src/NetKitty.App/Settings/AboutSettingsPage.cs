using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using NetKitty.App.Shell;
using NetKitty.Logic.App;
using NetKitty.Logic.Settings;
using NetKitty.Logic.Updates;

namespace NetKitty.App.Settings;

/// Settings → About: the version, updates, and what ships inside.
public sealed class AboutSettingsPage : UserControl, IDisposable
{
    readonly UpdatesModel updates;
    readonly TextBlock status = new() { Style = Form.Style("NkCaptionTextStyle"), TextWrapping = TextWrapping.Wrap };
    readonly ProgressBar progress = new() { Minimum = 0, Maximum = 100, Visibility = Visibility.Collapsed, Foreground = Form.Brush("NkAccentFillBrush") };
    readonly Button check;
    readonly Button restart;

    public AboutSettingsPage(AppModel app)
    {
        updates = app.Updates;
        AutomationProperties.SetAutomationId(status, "updateStatus");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        check = Form.Button("Check Now", () => _ = updates.CheckNow(), "checkForUpdates");
        restart = Form.Primary("Restart to Update", updates.RestartToUpdate, "restartToUpdate");

        var cards = new List<UIElement>
        {
            SettingsCards.Card("NetKitty", null,
                SettingsCards.Row("Version", null, Form.Note(SettingsPages.Version)),
                Form.Text("A free SSH client with an end-to-end encrypted vault you control.")),
        };
        if (updates.Kind != UpdaterKind.None)
        {
            var rows = new List<UIElement>
            {
                SettingsCards.Row("Check for updates automatically",
                    updates.Kind == UpdaterKind.Installed
                        ? "At start and every few hours. Updates download in the background and install when NetKitty restarts."
                        : "This copy doesn’t update itself; NetKitty says when a newer version is out.",
                    SettingsCards.Switch(updates.CheckAutomatically, v => updates.CheckAutomatically = v, "Check for updates automatically", "checkForUpdatesAutomatically")),
                SettingsCards.Row("Status", null, Form.Row(8, restart, check)),
                status,
                progress,
            };
            cards.Add(SettingsCards.Card("Updates", "Every update is checked against NetKitty’s signing key before it is installed.", rows.ToArray()));
        }
        cards.Add(SettingsCards.Card("Included", null,
            SettingsCards.Row("Inter", "SIL Open Font License 1.1", null),
            SettingsCards.Row("Source Code Pro", "SIL Open Font License 1.1", null),
            SettingsCards.Row("xterm.js", "MIT License", null),
            SettingsCards.Row("Velopack", "MIT License", null),
            SettingsCards.Row("Bouncy Castle", "MIT License", null)));
        Content = SettingsCards.Page(cards.ToArray());

        updates.PropertyChanged += OnChanged;
        Refresh();
    }

    public void Dispose() => updates.PropertyChanged -= OnChanged;

    void OnChanged(object? sender, PropertyChangedEventArgs e) => DispatcherQueue.TryEnqueue(Refresh);

    void Refresh()
    {
        status.Text = updates.Status;
        check.IsEnabled = updates.CanCheck;
        check.Visibility = updates.CanRestart ? Visibility.Collapsed : Visibility.Visible;
        restart.Visibility = updates.CanRestart ? Visibility.Visible : Visibility.Collapsed;
        progress.Visibility = updates.State == UpdateState.Downloading ? Visibility.Visible : Visibility.Collapsed;
        progress.IsIndeterminate = updates.State == UpdateState.Downloading && updates.Progress == 0;
        progress.Value = updates.Progress;
    }
}
