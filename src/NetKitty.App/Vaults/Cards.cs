using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NetKitty.Logic.Vault;

namespace NetKitty.App.Vaults;

/// One item as a card in Grid and as a row in List, as `VaultCard` and `VaultRow`: a badge, the
/// name and a second line. The selected one gets an accent border; hover lightens it and shows
/// the edit pencil. Single click selects, double click opens. From the keyboard it takes focus
/// with Tab: Space selects, Enter opens. UI Automation sees a list item with SelectionItem
/// (select) and Invoke (open).
sealed class VaultCard : UserControl
{
    readonly Border frame = new();
    readonly VaultLayout layout;
    readonly Button? pencil;
    bool selected;
    bool hovering;

    public event Action? Selected;
    public event Action? Opened;

    public VaultCard(VaultLayout layout, UIElement badge, string title, string subtitle, string id,
        string detail = "", bool isSelected = false, bool showsEdit = true, bool locked = false,
        bool placeholder = false, Action? onEdit = null, string? teamBadge = null)
    {
        this.layout = layout;
        selected = isSelected;
        Content = frame;
        frame.CornerRadius = Nk.CornerLg;
        Height = layout == VaultLayout.Grid ? Nk.CardHeight : Nk.RowHeight;
        frame.Padding = layout == VaultLayout.Grid ? Nk.T(Nk.SpaceSm + 2, 0, Nk.SpaceSm, 0) : Nk.T(Nk.SpaceXs, 0, Nk.SpaceMd, 0);
        frame.BorderThickness = Nk.T(layout == VaultLayout.Grid ? 2 : 1.5);

        var texts = Nk.Column(2,
            Nk.Text(title, Nk.FontBody, placeholder ? "NkTextSecondaryBrush" : "NkTextPrimaryBrush"),
            Nk.Text(subtitle, Nk.FontCaption, "NkTextSecondaryBrush"));
        texts.VerticalAlignment = VerticalAlignment.Center;

        var trailing = Nk.Row(Nk.SpaceSm);
        trailing.VerticalAlignment = VerticalAlignment.Center;
        if (teamBadge is not null)
            trailing.Children.Add(new Border
            {
                Background = Nk.B("NkAccentSoftBrush"),
                CornerRadius = Nk.CornerSm,
                Padding = Nk.T(6, 1),
                Child = Nk.Text(teamBadge, Nk.FontMicro),
            });
        if (layout == VaultLayout.List && detail.Length > 0)
            trailing.Children.Add(Nk.Text(detail, Nk.FontCaption, "NkTextTertiaryBrush"));
        if (locked)
        {
            trailing.Children.Add(Nk.Icon(Nk.GlyphLock, 11, "NkTextTertiaryBrush").Tip("Written by a newer NetKitty. Update to edit it."));
        }
        else if (showsEdit && onEdit is not null)
        {
            pencil = Nk.IconButton(Nk.GlyphEdit, "Edit", onEdit, id + ".edit", "NkTextPrimaryBrush");
            pencil.Opacity = 0;
            trailing.Children.Add(pencil);
        }

        var row = Nk.Columns("auto,*,auto", badge, texts, trailing);
        row.ColumnSpacing = Nk.SpaceMd;
        frame.Child = row;
        Paint();
        this.Id(id);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, title);

        PointerEntered += (_, _) => { hovering = true; Paint(); };
        PointerExited += (_, _) => { hovering = false; Paint(); };
        Tapped += (_, e) =>
        {
            e.Handled = true;
            Selected?.Invoke();
        };
        DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            Opened?.Invoke();
        };
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Opened?.Invoke(); }
            else if (e.Key == Windows.System.VirtualKey.Space) { e.Handled = true; Selected?.Invoke(); }
        };
    }

    internal void Select() => Selected?.Invoke();
    internal void Open() => Opened?.Invoke();

    protected override AutomationPeer OnCreateAutomationPeer() => new VaultCardPeer(this);

    sealed class VaultCardPeer(VaultCard card) : FrameworkElementAutomationPeer(card), IInvokeProvider, ISelectionItemProvider
    {
        protected override object? GetPatternCore(PatternInterface pattern) =>
            pattern is PatternInterface.Invoke or PatternInterface.SelectionItem ? this : base.GetPatternCore(pattern);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;
        protected override string GetClassNameCore() => nameof(VaultCard);
        protected override bool IsKeyboardFocusableCore() => true;

        public void Invoke() => card.Open();
        public bool IsSelected => card.IsSelected;
        public IRawElementProviderSimple? SelectionContainer => null;
        public void Select() => card.Select();
        public void AddToSelection() => card.Select();
        public void RemoveFromSelection() { }
    }

    public bool IsSelected
    {
        get => selected;
        set { selected = value; Paint(); }
    }

    void Paint()
    {
        if (layout == VaultLayout.Grid)
        {
            frame.Background = Nk.B(hovering ? "NkBgHoverBrush" : "NkBgSurfaceBrush");
        }
        else
        {
            frame.Background = selected ? Nk.B("NkBgSelectedBrush") : hovering ? Nk.B("NkBgHoverBrush") : Nk.Transparent;
        }
        frame.BorderBrush = selected ? Nk.B("NkAccentPrimaryBrush") : Nk.Transparent;
        if (pencil is not null) pencil.Opacity = hovering ? 1 : 0;
    }
}

/// Cards in a grid, or full-width rows in a list.
static class CardGrid
{
    public static AdaptiveGrid Make(VaultLayout layout, double? minimum = null) => new()
    {
        MinItemWidth = minimum ?? Nk.CardMinWidth,
        Spacing = Nk.SpaceMd,
        RowSpacing = layout == VaultLayout.Grid ? Nk.SpaceMd : 2,
        SingleColumn = layout == VaultLayout.List,
    };
}

/// The right end of a section's toolbar: Grid or List, the tag filter where items have tags,
/// and Sort, as `VaultViewControls`. Each section keeps its own choice.
sealed class ViewControls : StackPanel
{
    public ViewControls(VaultViewSection section, VaultPreferences preferences, string identifier, Action changed,
        Func<IReadOnlyList<string>>? tags = null, HashSet<string>? tagFilter = null)
    {
        Orientation = Orientation.Horizontal;
        Spacing = Nk.SpaceXs;
        VerticalAlignment = VerticalAlignment.Center;

        var layout = preferences.Layout(section);
        var view = Nk.IconButton(layout == VaultLayout.Grid ? Nk.GlyphGroup : Nk.GlyphList, "Grid or list", () => { }, identifier + "View", "NkTextPrimaryBrush");
        view.Flyout = Nk.Menu(
            Check("Grid", layout == VaultLayout.Grid, () => { preferences.SetLayout(section, VaultLayout.Grid); changed(); }),
            Check("List", layout == VaultLayout.List, () => { preferences.SetLayout(section, VaultLayout.List); changed(); }));
        Children.Add(view);

        if (tags is not null && tagFilter is not null)
        {
            var filter = Nk.IconButton(Nk.GlyphTag, "Filter by tag", () => { }, identifier + "TagFilter",
                tagFilter.Count == 0 ? "NkTextPrimaryBrush" : "NkAccentPrimaryBrush");
            var menu = new MenuFlyout();
            menu.Opening += (_, _) =>
            {
                menu.Items.Clear();
                var all = tags();
                if (all.Count == 0) menu.Items.Add(new MenuFlyoutItem { Text = "No tags yet", IsEnabled = false });
                foreach (var tag in all)
                {
                    var item = new ToggleMenuFlyoutItem { Text = tag, IsChecked = tagFilter.Contains(tag) };
                    item.Click += (_, _) =>
                    {
                        if (!tagFilter.Remove(tag)) tagFilter.Add(tag);
                        changed();
                    };
                    menu.Items.Add(item);
                }
                if (tagFilter.Count > 0)
                {
                    menu.Items.Add(Nk.Separator());
                    menu.Items.Add(Nk.Item("Clear Filter", () => { tagFilter.Clear(); changed(); }));
                }
            };
            filter.Flyout = menu;
            Children.Add(filter);
        }

        var sort = preferences.Sort(section);
        var sorter = Nk.IconButton(Nk.GlyphSort, "Sort", () => { }, identifier + "Sort",
            sort == HostSort.NameAscending ? "NkTextPrimaryBrush" : "NkAccentPrimaryBrush");
        sorter.Flyout = Nk.Menu(
            Check(HostSort.NameAscending.Title(), sort == HostSort.NameAscending, () => { preferences.SetSort(section, HostSort.NameAscending); changed(); }),
            Check(HostSort.NameDescending.Title(), sort == HostSort.NameDescending, () => { preferences.SetSort(section, HostSort.NameDescending); changed(); }));
        Children.Add(sorter);
    }

    static ToggleMenuFlyoutItem Check(string text, bool on, Action action)
    {
        var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = on };
        item.Click += (_, _) => action();
        return item;
    }
}
