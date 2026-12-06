using Microsoft.UI.Xaml.Controls;
using NetKitty.App.Shell;
using NetKitty.Logic.Settings;

namespace NetKitty.App.Settings;

/// Settings → About: the version, and what ships inside.
public sealed class AboutSettingsPage : UserControl
{
    public AboutSettingsPage()
    {
        Content = SettingsCards.Page(
            SettingsCards.Card("NetKitty", null,
                SettingsCards.Row("Version", null, Form.Note(SettingsPages.Version)),
                Form.Text("A free SSH client with an end-to-end encrypted vault you control.")),
            SettingsCards.Card("Included", null,
                SettingsCards.Row("Inter", "SIL Open Font License 1.1", null),
                SettingsCards.Row("Source Code Pro", "SIL Open Font License 1.1", null),
                SettingsCards.Row("xterm.js", "MIT License", null)));
    }
}
