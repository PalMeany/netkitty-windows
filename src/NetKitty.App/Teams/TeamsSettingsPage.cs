using Microsoft.UI.Xaml.Controls;
using NetKitty.App.Settings;
using NetKitty.App.Shell;
using NetKitty.Logic.App;

namespace NetKitty.App.Teams;

/// Settings → Teams.
public sealed class TeamsSettingsPage : UserControl
{
    public TeamsSettingsPage(AppModel app)
    {
        Content = SettingsCards.Page(SettingsCards.Card("Teams", null, Form.Text("Teams come with an account.")));
    }
}
