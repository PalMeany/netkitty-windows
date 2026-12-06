using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NetKitty.Logic.Sftp;

namespace NetKitty.App.Sftp;

/// The menus panes share: the title's switcher, and plain items.
static class PaneMenus
{
    /// A menu is no place to scroll through hundreds; the picker has a search field.
    const int MenuLimit = 40;

    public static MenuFlyoutItem Item(string text, string glyph, Action action, bool enabled = true, string? id = null)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
        if (id is not null) AutomationProperties.SetAutomationId(item, id);
        item.Click += (_, _) => action();
        return item;
    }

    /// The pane's title as a menu, as on the Mac: Local, the hosts, and Choose Host… for the
    /// searchable list. What the pane shows now has a check.
    public static void FillSourceMenu(MenuFlyout menu, SftpTabModel tab, PaneSource? current, Action<PaneSource?> pick)
    {
        menu.Items.Clear();
        var local = Item("Local", current?.IsLocal == true ? SftpUi.CheckGlyph : SftpUi.LaptopGlyph,
            () => pick(PaneSource.Local), true, "sourceLocal");
        menu.Items.Add(local);
        menu.Items.Add(new MenuFlyoutSeparator());
        var hosts = tab.HostsMatching("");
        foreach (var host in hosts.Take(MenuLimit))
        {
            var id = host.Id!;
            var item = new MenuFlyoutItem { Text = host.Label };
            if (current?.HostId == id) item.Icon = new FontIcon { Glyph = SftpUi.CheckGlyph };
            AutomationProperties.SetAutomationId(item, "sourceHost");
            AutomationProperties.SetName(item, host.Label);
            item.Click += (_, _) => pick(PaneSource.Host(id));
            menu.Items.Add(item);
        }
        if (hosts.Count == 0) menu.Items.Add(new MenuFlyoutItem { Text = "No hosts yet", IsEnabled = false });
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Choose Host…", "\uE721", () => pick(null), true, "sourceChoose"));
    }
}
