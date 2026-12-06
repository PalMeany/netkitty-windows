using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using NetKitty.Logic.Vault;

namespace NetKitty.App.Vaults;

/// A section: a toolbar band on top and the cards scrolling below it. The band is built once,
/// so the search field keeps its focus while the cards are drawn again.
abstract class ScreenBase : IVaultScreen
{
    protected VaultContext C { get; }
    readonly Grid root = new();
    readonly StackPanel body = Nk.Column(Nk.SpaceMd);
    readonly ScrollViewer scroll;
    readonly Border band = new();
    readonly Border trailing = new();
    protected TextBox? SearchBox { get; private set; }
    protected string Query => SearchBox?.Text ?? "";

    protected ScreenBase(VaultContext context)
    {
        C = context;
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Background = Nk.B("NkBgAppBrush");
        band.Background = Nk.B("NkBgSidebarBrush");
        band.BorderBrush = Nk.B("NkBorderSubtleBrush");
        band.BorderThickness = Nk.T(0, 0, 0, 1);
        root.Children.Add(band);
        body.Padding = Nk.T(Nk.SpaceXl, Nk.SpaceMd, Nk.SpaceXl, Nk.SpaceXxl);
        scroll = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsTabStop = true };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        scroll.KeyDown += OnKey;
        root.Tapped += (_, _) => BackgroundTapped();
    }

    public FrameworkElement View => root;

    /// The band above the cards: the left part, a search field, and the view controls.
    protected void SetToolbar(UIElement left, string? searchPrompt, string searchId)
    {
        var grid = Nk.Columns("auto,*,auto,auto", left);
        grid.Padding = Nk.T(Nk.SpaceXl, Nk.SpaceMd);
        if (searchPrompt is not null)
        {
            var search = SearchField(searchPrompt, searchId, Refresh);
            search.MaxWidth = 260;
            search.MinWidth = 180;
            Grid.SetColumn(search, 2);
            grid.Children.Add(search);
        }
        Grid.SetColumn(trailing, 3);
        grid.Children.Add(trailing);
        band.Child = grid;
    }

    /// For a band of its own making, as Hosts' omnibox.
    protected void SetBand(UIElement content) => band.Child = content;

    /// The view controls at the right of the band, drawn again on every refresh.
    protected void SetTrailing(UIElement? content) => trailing.Child = content;

    /// A search field, as `NKSearchField`.
    protected FrameworkElement SearchField(string prompt, string id, Action changed)
    {
        var box = Nk.BareTextBox("", prompt).Id(id).Named(prompt);
        SearchBox = box;
        var clear = Nk.IconButton(Nk.GlyphClose, "Clear", () => box.Text = "", id + "Clear", "NkTextTertiaryBrush");
        clear.Width = clear.Height = 24;
        clear.Visibility = Visibility.Collapsed;
        box.TextChanged += (_, _) =>
        {
            clear.Visibility = box.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            changed();
        };
        var row = Nk.Columns("16,*,auto", Nk.Icon(Nk.GlyphSearch, 12, "NkTextTertiaryBrush"), box, clear);
        return new Border
        {
            Background = Nk.B("NkBgSelectedBrush"),
            CornerRadius = new CornerRadius(Nk.RadiusMd),
            Padding = Nk.T(Nk.SpaceSm, 0, 2, 0),
            Height = 32,
            Child = row,
        };
    }

    public void FocusSearch() => SearchBox?.Focus(FocusState.Keyboard);

    public void Refresh()
    {
        body.Children.Clear();
        foreach (var element in Build())
            if (element is not null) body.Children.Add(element);
    }

    /// What scrolls: section titles and card grids, or an empty state.
    protected abstract IEnumerable<UIElement?> Build();

    /// Enter, E and Delete on the selected card.
    protected virtual void OnKey(object sender, KeyRoutedEventArgs e) { }

    protected virtual void BackgroundTapped() { }

    /// Cards in a grid under a title.
    protected static IEnumerable<UIElement> Block(string title, AdaptiveGrid grid, bool first)
    {
        var heading = Nk.SectionTitle(title);
        if (!first) heading.Margin = Nk.T(0, Nk.SpaceLg, 0, 0);
        yield return heading;
        yield return grid;
    }

    protected VaultLayout Layout(VaultViewSection section) => C.Preferences.Layout(section);
    protected HostSort Sort(VaultViewSection section) => C.Preferences.Sort(section);
}
