using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NetKitty.App.Shell;
using NetKitty.Logic.App;
using NetKitty.Logic.Settings;
using Windows.Graphics;

namespace NetKitty.App.Settings;

public sealed partial class SettingsWindow : Window
{
    /// Pages other areas own. The terminal area sets Terminal (its settings model is its own);
    /// AI belongs to the terminal area too. Until then a card says where they will be.
    public static Dictionary<SettingsPage, Func<AppModel, UIElement>> PageFactories { get; } = new();

    readonly AppModel model;
    readonly Dictionary<SettingsPage, Button> navigation = new();
    SettingsPage page = SettingsPage.Account;
    public Sheets Sheets { get; }

    public SettingsWindow(AppModel model)
    {
        this.model = model;
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragBand);
        AppWindow.SetIcon("Assets/NetKitty.ico");
        AppWindow.Resize(new SizeInt32(1000, 680));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
        }
        Sheets = new Sheets(SheetHost);
        Root.Loaded += (_, _) => Sheets.Register(Root.XamlRoot);

        foreach (var item in Enum.GetValues<SettingsPage>())
        {
            var label = Form.Row(10,
                new FontIcon { Glyph = SettingsPages.Glyph(item), FontSize = 15 },
                new TextBlock { Text = SettingsPages.Title(item), Style = Form.Style("NkBodyTextStyle"), VerticalAlignment = VerticalAlignment.Center });
            var button = new Button
            {
                Style = Form.Style("NkToolbarButtonStyle"), Content = label, MinHeight = 34,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 0, 12, 0),
            };
            var target = item;
            button.Click += (_, _) => Show(target);
            AutomationProperties.SetName(button, SettingsPages.Title(item));
            AutomationProperties.SetAutomationId(button, "settings" + item);
            navigation[item] = button;
            Navigation.Children.Add(button);
        }

        foreach (var (mode, title) in AppearanceSetting.Choices)
            ThemePicker.Items.Add(new ComboBoxItem { Content = title, Tag = mode });
        ThemePicker.SelectedIndex = AppearanceSetting.Choices.ToList().FindIndex(c => c.Mode == model.Appearance.Mode);
        VersionText.Text = $"NetKitty {SettingsPages.Version}";

        ThemeManager.Track(this);
        Show(SettingsPage.Account);
    }

    public void Show(string name)
    {
        if (SettingsPages.Parse(name) is { } target) Show(target);
    }

    public void Show(SettingsPage target)
    {
        page = target;
        foreach (var (item, button) in navigation)
        {
            button.Background = item == page ? Form.Brush("NkBgSelectedBrush") : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            AutomationSelection.Set(button, item == page);
        }
        (Page.Content as IDisposable)?.Dispose();
        Page.Content = PageFactories.TryGetValue(page, out var factory) ? factory(model) : page switch
        {
            SettingsPage.Account => new AccountSettingsPage(model),
            SettingsPage.Teams => new NetKitty.App.Teams.TeamsSettingsPage(model),
            SettingsPage.Security => new SecuritySettingsPage(model),
            SettingsPage.Shortcuts => new ShortcutsSettingsPage(),
            SettingsPage.About => new AboutSettingsPage(model),
            _ => SettingsCards.Placeholder(page),
        };
        PageScroller.ChangeView(null, 0, null, true);
    }

    void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThemePicker.SelectedItem is ComboBoxItem { Tag: AppearanceMode mode }) model.Appearance.Mode = mode;
    }
}
