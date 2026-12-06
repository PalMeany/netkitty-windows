using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace NetKitty.Logic.Shell;

public enum TabKind { Vaults, Sftp, Terminal }

/// What a session tab shows next to its title, as the Mac's tab glyph: quiet while connected,
/// a spinner while connecting, dimmed once ended, red on failure.
public enum TabStatus { Idle, Connecting, Connected, Ended, Failed }

/// Optional: what a tab's content tells the tab strip. A content that does not implement it
/// still gets its `Title` property mirrored, if it has one.
public interface ITabContent : INotifyPropertyChanged
{
    string Title { get; }
    TabStatus TabStatus { get; }
    /// Something is running in it, so closing asks first. Counted in sessions.
    int LiveCount { get; }
    /// The tab is gone: end what it runs.
    void Close();
}

/// One tab in the title bar. `Content` is the area's model (TerminalTabModel,
/// SftpTabModel, or null for Vaults); the app picks the view from its type.
public sealed partial class TabItem : ObservableObject
{
    public Guid Id { get; } = Guid.NewGuid();
    public TabKind Kind { get; init; }
    public bool IsPinned => Kind != TabKind.Terminal;

    [ObservableProperty] private string title = "";
    /// The name given with Rename…; it wins over the content's title.
    [ObservableProperty] private string? customTitle;
    [ObservableProperty] private TabStatus status;
    [ObservableProperty] private bool isSelected;

    public string DisplayTitle => CustomTitle ?? Title;

    partial void OnTitleChanged(string value) => OnPropertyChanged(nameof(DisplayTitle));
    partial void OnCustomTitleChanged(string? value) => OnPropertyChanged(nameof(DisplayTitle));

    object? content;
    public object? Content
    {
        get => content;
        init
        {
            content = value;
            if (value is INotifyPropertyChanged observable)
            {
                Mirror();
                observable.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName is null or "Title" or nameof(ITabContent.TabStatus)) Mirror();
                };
            }
        }
    }

    /// Live sessions in this tab: closing them asks first.
    public int LiveCount => Content is ITabContent tab ? tab.LiveCount : 0;

    void Mirror()
    {
        if (content is ITabContent tab)
        {
            Title = tab.Title;
            Status = tab.TabStatus;
        }
        else if (content?.GetType().GetProperty("Title")?.GetValue(content) is string text)
        {
            Title = text;
        }
    }
}

/// The title bar's tabs, as `TabStrip` and `SessionManager` on the Mac. Owner: shell.
/// Vaults and SFTP are pinned on the left; session tabs follow in the order the user left
/// them.
public sealed partial class SessionTabs : ObservableObject
{
    public ObservableCollection<TabItem> Items { get; } = new();
    public TabItem VaultsTab { get; }
    public TabItem SftpTab { get; }

    [ObservableProperty] private TabItem? selected;

    /// Session tabs in the order they were last shown, to pick the next one on close.
    readonly List<TabItem> recent = new();

    /// Asks before closing tabs with this many live sessions. Null closes without asking.
    public Func<int, Task<bool>>? ConfirmClose { get; set; }

    /// A session tab left the strip, after its content was closed. Reopen Closed Tab and the
    /// recents keep a record from here.
    public event Action<TabItem>? TabClosed;

    public SessionTabs(object? sftpContent = null)
    {
        VaultsTab = new TabItem { Kind = TabKind.Vaults, Title = "Vaults" };
        SftpTab = new TabItem { Kind = TabKind.Sftp, Content = sftpContent, Title = "SFTP" };
        Items.Add(VaultsTab);
        Items.Add(SftpTab);
        Selected = VaultsTab;
    }

    public IEnumerable<TabItem> Sessions => Items.Where(t => !t.IsPinned);
    public int SessionCount => Items.Count(t => !t.IsPinned);
    public int PinnedCount => Items.Count(t => t.IsPinned);
    public TabItem? SelectedSession => Selected is { IsPinned: false } tab ? tab : null;
    public int LiveCount => Sessions.Sum(t => t.LiveCount);

    partial void OnSelectedChanged(TabItem? oldValue, TabItem? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is null) return;
        newValue.IsSelected = true;
        if (!newValue.IsPinned)
        {
            recent.Remove(newValue);
            recent.Add(newValue);
        }
    }

    public void Select(TabItem tab)
    {
        if (Items.Contains(tab)) Selected = tab;
    }

    public void ShowVaults() => Selected = VaultsTab;
    public void ShowSftp() => Selected = SftpTab;

    /// Adds a session after the selected one, or at the end, and shows it.
    public TabItem Add(TabItem tab)
    {
        if (Items.Contains(tab))
        {
            Selected = tab;
            return tab;
        }
        if (tab.IsPinned) throw new ArgumentException("Vaults and SFTP are already in the strip.", nameof(tab));
        var at = SelectedSession is { } current ? Items.IndexOf(current) + 1 : Items.Count;
        Items.Insert(at, tab);
        Selected = tab;
        return tab;
    }

    /// Closes a session tab, asking first when something runs in it. False when it stays.
    public async Task<bool> Close(TabItem tab)
    {
        if (tab.IsPinned || !Items.Contains(tab)) return false;
        if (tab.LiveCount > 0 && ConfirmClose is { } confirm && !await confirm(tab.LiveCount)) return false;
        Discard(tab);
        return true;
    }

    /// Ctrl+W: closes the session tab that is showing. On a pinned tab it does nothing:
    /// on Windows the window is the app, and Ctrl+W must not quit it.
    public Task<bool> CloseActive() =>
        SelectedSession is { } tab ? Close(tab) : Task.FromResult(false);

    public async Task<bool> CloseOthers(TabItem keep)
    {
        var others = Sessions.Where(t => t != keep).ToList();
        if (others.Count == 0) return false;
        var live = others.Sum(t => t.LiveCount);
        if (live > 0 && ConfirmClose is { } confirm && !await confirm(live)) return false;
        others.ForEach(Discard);
        if (!keep.IsPinned && Items.Contains(keep)) Selected = keep;
        return true;
    }

    /// The vault these sessions came from has gone: every session ends, with no question.
    public void CloseAll()
    {
        foreach (var tab in Sessions.ToList()) Discard(tab);
        Selected = VaultsTab;
    }

    void Discard(TabItem tab)
    {
        var index = Items.IndexOf(tab);
        if (index < 0) return;
        (tab.Content as ITabContent)?.Close();
        Items.RemoveAt(index);
        recent.Remove(tab);
        if (Selected == tab)
        {
            var sessions = Sessions.ToList();
            if (recent.Count > 0) Selected = recent[^1];
            else if (sessions.Count > 0) Selected = Items[Math.Min(index, Items.Count - 1)];
            else Selected = VaultsTab;
        }
        tab.IsSelected = Selected == tab;
        TabClosed?.Invoke(tab);
    }

    /// Moves a session tab to a place among the session tabs (0 is the first after SFTP).
    public void Move(TabItem tab, int sessionIndex)
    {
        if (tab.IsPinned) return;
        var from = Items.IndexOf(tab);
        if (from < 0) return;
        var to = PinnedCount + Math.Clamp(sessionIndex, 0, SessionCount - 1);
        if (to != from) Items.Move(from, to);
    }

    /// Move Tab Left and Right: the shown session tab swaps with its neighbour. Session tabs
    /// stay after the pinned ones, and the ends do not wrap.
    public void MoveSelected(int offset)
    {
        if (SelectedSession is not { } tab) return;
        var index = Items.IndexOf(tab) - PinnedCount;
        var target = index + offset;
        if (target < 0 || target >= SessionCount) return;
        Move(tab, target);
    }

    /// Ctrl+1 to Ctrl+8 pick a tab by position, and Ctrl+9 the last one.
    public void SelectNumber(int number)
    {
        if (number < 1 || Items.Count == 0) return;
        if (number == 9) { Selected = Items[^1]; return; }
        if (number <= Items.Count) Selected = Items[number - 1];
    }

    public void SelectNext() => Step(1);
    public void SelectPrevious() => Step(-1);

    void Step(int offset)
    {
        var index = Selected is null ? -1 : Items.IndexOf(Selected);
        if (index < 0) { Selected = VaultsTab; return; }
        Selected = Items[(index + offset + Items.Count) % Items.Count];
    }

    /// An empty name gives the tab back its own title.
    public void Rename(TabItem tab, string? name)
    {
        if (tab.IsPinned) return;
        var trimmed = name?.Trim();
        tab.CustomTitle = string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}
