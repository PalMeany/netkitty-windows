using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NetKitty.App.Shell;
using NetKitty.Logic.App;

namespace NetKitty.App.Settings;

/// Settings → Security: auto-lock, and where the keys are kept.
public sealed class SecuritySettingsPage : UserControl
{
    /// More cards for this page from other areas (the terminal's Reopen tabs on launch).
    public static List<Func<AppModel, UIElement>> ExtraCards { get; } = new();

    public SecuritySettingsPage(AppModel app)
    {
        var after = new ComboBox { Style = Form.Style("NkComboBoxStyle"), MinWidth = 130 };
        foreach (var (minutes, title) in AutoLock.Choices) after.Items.Add(new ComboBoxItem { Content = title, Tag = minutes });
        after.SelectedIndex = Math.Max(0, AutoLock.Choices.ToList().FindIndex(c => c.Minutes == app.AutoLock.Minutes));
        after.SelectionChanged += (_, _) =>
        {
            if (after.SelectedItem is ComboBoxItem { Tag: int minutes }) app.AutoLock.Minutes = minutes;
        };
        AutomationProperties.SetName(after, "Lock after");
        AutomationProperties.SetAutomationId(after, "autoLockMinutes");

        var cards = new List<UIElement>
        {
            SettingsCards.Card("Lock", null,
                SettingsCards.Row("Lock after", null, after),
                SettingsCards.Row("Lock when the PC sleeps or the screen locks", null,
                    SettingsCards.Switch(app.AutoLock.LockOnSleep, v => app.AutoLock.LockOnSleep = v, "Lock on sleep", "lockOnSleep")),
                SettingsCards.Row("Lock now", null, Form.Button($"Lock ({Logic.Shell.Shortcuts.Combo(Logic.Shell.ShortcutAction.Lock)?.Text})", app.Lock, "lockNow"))),
            SettingsCards.Card("Keys", null,
                SettingsCards.Row("Where keys are kept",
                    "In Windows Credential Manager for your user, and larger ones encrypted with DPAPI in NetKitty’s data folder. Windows Hello is not used.",
                    null)),
        };
        foreach (var extra in ExtraCards) cards.Add(extra(app));
        Content = SettingsCards.Page(cards.ToArray());
    }
}
