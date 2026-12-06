using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace NetKitty.Logic.Shell;

public enum TabKind { Vaults, Sftp, Terminal }

/// One tab in the title bar. `Content` is the area's model (TerminalTabModel,
/// SftpTabModel, or null for Vaults); the app picks the view from its type.
public sealed partial class TabItem : ObservableObject
{
    public Guid Id { get; } = Guid.NewGuid();
    public TabKind Kind { get; init; }
    public object? Content { get; init; }
    [ObservableProperty] private string title = "";
}

/// The title bar's tabs, as `SessionTabs` on the Mac. Owner: shell. Vaults and SFTP are
/// fixed on the left; terminal tabs follow.
public sealed partial class SessionTabs : ObservableObject
{
    public ObservableCollection<TabItem> Items { get; } = new()
    {
        new TabItem { Kind = TabKind.Vaults, Title = "Vaults" },
    };

    [ObservableProperty] private TabItem? selected;

    public SessionTabs() => selected = Items[0];

    public TabItem Add(TabItem tab)
    {
        Items.Add(tab);
        Selected = tab;
        return tab;
    }
}
